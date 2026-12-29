using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector;
using SaveApp.Contracts;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Persistence;
using SaveApp.Users;

namespace SaveApp.Search.Cards;

/// <summary>Keeps the current user's card vectors up to date.</summary>
public interface ICardEmbedder
{
    /// <summary>Embeds the card if its text changed, and stores the vector.</summary>
    /// <param name="card">The event's <c>card</c> JSON.</param>
    Task EmbedAsync(JsonElement card, long version, CancellationToken cancellationToken);
}

/// <summary>
/// Events arrive in any order and more than once, and two may be applied at the same time. So each change is one upsert
/// guarded by the version in SQL. The read before it only saves work (skip an old event, reuse a vector).
/// </summary>
public sealed class CardEmbedder(SearchDbContext db, ICurrentUser user, EmbeddingService embeddings) : ICardEmbedder
{
    public async Task EmbedAsync(JsonElement card, long version, CancellationToken cancellationToken)
    {
        var incoming = card.Deserialize<CardResponse>(CardJson.Options)!;
        var stored = await db.CardEmbeddings.AsNoTracking().SingleOrDefaultAsync(c => c.CardId == incoming.Id, cancellationToken);
        if (stored?.Version >= version) return;

        // A move, reorder, favorite or archive keeps the text, so it keeps the vector too.
        var text = CardText.For(incoming);
        var hash = CardText.Hash(text);
        var embedding = stored is not null && stored.TextHash.AsSpan().SequenceEqual(hash)
            ? stored.Embedding
            : new Vector((await embeddings.GetDocumentEmbeddingAsync(text, cancellationToken)).ToArray());

        try
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO search.card_embeddings (card_id, user_id, version, embedding, text_hash)
                VALUES ({incoming.Id}, {user.UserId}, {version}, {embedding}, {hash})
                ON CONFLICT (card_id) DO UPDATE
                SET version = excluded.version, embedding = excluded.embedding, text_hash = excluded.text_hash
                WHERE card_embeddings.version < excluded.version
                """, cancellationToken);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            // The card was deleted after this event was sent, so there is nothing to embed.
        }
    }
}
