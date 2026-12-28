using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pgvector;
using SaveApp.Contracts;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Persistence;
using SaveApp.Users;

namespace SaveApp.Search.Cards;

/// <summary>Applies card events to the current user's rows, by the rules in contracts/schemas/events.yaml.</summary>
public interface ICardIndex
{
    /// <param name="card">The event's <c>card</c> JSON, stored as it is.</param>
    Task UpsertAsync(JsonElement card, long version, CancellationToken cancellationToken);

    Task DeleteAsync(string cardId, long version, CancellationToken cancellationToken);
}

/// <summary>
/// Events arrive in any order and more than once, and two may be applied at the same time. So each change is one upsert
/// guarded by the version in SQL. The read before it only saves work (skip an old event, reuse a vector).
/// </summary>
public sealed class CardIndex(SearchDbContext db, ICurrentUser user, EmbeddingService embeddings) : ICardIndex
{
    public async Task UpsertAsync(JsonElement card, long version, CancellationToken cancellationToken)
    {
        var incoming = card.Deserialize<CardResponse>(CardJson.Options)!;
        var stored = await db.Cards.AsNoTracking().SingleOrDefaultAsync(c => c.CardId == incoming.Id, cancellationToken);
        if (stored?.Version >= version) return;

        // A move, reorder, favorite or archive keeps the text, so it keeps the vector too.
        var text = CardText.For(incoming);
        var embedding = stored is { Card: { } old, Embedding: { } vector } && CardText.For(old) == text
            ? vector
            : new Vector((await embeddings.GetDocumentEmbeddingAsync(text, cancellationToken)).ToArray());

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO search.cards (user_id, card_id, version, card, embedding, deleted_at)
            VALUES ({user.UserId}, {incoming.Id}, {version}, {card.GetRawText()}::jsonb, {embedding}, NULL)
            ON CONFLICT (user_id, card_id) DO UPDATE
            SET version = excluded.version, card = excluded.card, embedding = excluded.embedding, deleted_at = NULL
            WHERE cards.version < excluded.version
            """, cancellationToken);
    }

    public Task DeleteAsync(string cardId, long version, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO search.cards (user_id, card_id, version, card, embedding, deleted_at)
            VALUES ({user.UserId}, {cardId}, {version}, NULL, NULL, now())
            ON CONFLICT (user_id, card_id) DO UPDATE
            SET version = excluded.version, card = NULL, embedding = NULL, deleted_at = excluded.deleted_at
            WHERE cards.version < excluded.version
            """, cancellationToken);
}
