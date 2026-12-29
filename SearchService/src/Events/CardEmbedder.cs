using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SaveApp.Contracts;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Persistence;
using SaveApp.Users;

namespace SaveApp.Search.Events;

/// <summary>
/// Applies one <see cref="CollectionsEvent"/> to <c>search.card_embeddings</c>, from the event alone. Events arrive in any
/// order and more than once: the version check in the SQL ignores the old ones. The read before it only saves an embedding.
/// </summary>
public sealed class CardEmbedder(SearchDbContext db, IUserContext user, EmbeddingService embeddingService)
{
    /// <summary>How long a deleted card's row blocks late events: 1 day of send retries + 7 days in Kafka, and some spare.</summary>
    private const int DeletedRowDays = 14;

    // JSON, not CollectionsEvent: a type added later isn't in this build's enum and must be skipped, not fail.
    public async Task ApplyAsync(JsonElement e, CancellationToken cancellationToken)
    {
        switch (e.GetProperty("type").GetString())
        {
            case nameof(CollectionsEventType.CARD_CREATED):
            case nameof(CollectionsEventType.CARD_UPDATED):
            case nameof(CollectionsEventType.CARD_MOVED):
                user.Set(e.GetProperty("userId").GetString()!);
                await UpsertAsync(e.GetProperty("card").Deserialize<CardResponse>()!, e.GetProperty("version").GetInt64(), cancellationToken);
                break;

            // A deleted collection's cards each have their own CARD_DELETED.
            case nameof(CollectionsEventType.CARD_DELETED):
                user.Set(e.GetProperty("userId").GetString()!);
                await DeleteAsync(e.GetProperty("deleted").GetProperty("id").GetString()!, e.GetProperty("version").GetInt64(), cancellationToken);
                break;
        }
    }

    private async Task UpsertAsync(CardResponse card, long version, CancellationToken cancellationToken)
    {
        var stored = await db.CardEmbeddings.AsNoTracking().FirstOrDefaultAsync(c => c.CardId == card.Id, cancellationToken);
        if (stored?.Version >= version) return;

        var text = card.ToText();
        var hash = CardText.Hash(text);
        var embedding = stored?.TextHash?.SequenceEqual(hash) == true
            ? stored.Embedding!
            : EmbeddingService.ToVector(await embeddingService.GetDocumentEmbeddingAsync(text, cancellationToken));

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO search.card_embeddings (card_id, user_id, version, embedding, text_hash)
            VALUES ({card.Id}, {user.UserId}, {version}, {embedding}, {hash})
            ON CONFLICT (card_id) DO UPDATE
            SET user_id = excluded.user_id, version = excluded.version, embedding = excluded.embedding,
                text_hash = excluded.text_hash, deleted_at = NULL
            WHERE card_embeddings.version < excluded.version
            """, cancellationToken);
    }

    private async Task DeleteAsync(string cardId, long version, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO search.card_embeddings (card_id, user_id, version, deleted_at)
            VALUES ({cardId}, {user.UserId}, {version}, now())
            ON CONFLICT (card_id) DO UPDATE
            SET user_id = excluded.user_id, version = excluded.version, embedding = NULL, text_hash = NULL, deleted_at = excluded.deleted_at
            WHERE card_embeddings.version < excluded.version
            """, cancellationToken);

        // Only this user's rows (query filter).
        await db.CardEmbeddings
            .Where(c => c.DeletedAt < DateTimeOffset.UtcNow.AddDays(-DeletedRowDays))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
