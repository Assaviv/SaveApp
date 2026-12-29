using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;
using SaveApp.Contracts;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Persistence;
using SaveApp.Users;

namespace SaveApp.Search.Rag;

/// <summary>Finds the user's nearest cards. The only place that reads cards, from CollectionsService's read view.</summary>
public sealed class CardSearch(SearchDbContext db, EmbeddingService embeddingService, ICurrentUser user)
{
    public async Task<List<CardResponse>> SearchCardsAsync(string query, double maxDistance = 0.5, int take = 3)
    {
        var userId = user.UserId; // first: without a user this is a 401, and nothing is embedded
        var queryVector = EmbeddingService.ToVector(await embeddingService.GetQueryEmbeddingAsync(query));

        // Exact nearest matches over this user's embeddings only (user_id index). Deleted cards have no embedding.
        var ids = await db.CardEmbeddings
            .Where(e => e.Embedding != null)
            .Select(e => new { e.CardId, Distance = e.Embedding!.CosineDistance(queryVector) })
            .Where(x => x.Distance <= maxDistance)
            .OrderBy(x => x.Distance)
            .Take(take)
            .Select(x => x.CardId)
            .ToArrayAsync();

        // A second query, not a join: a join would make Postgres read all of the user's cards from the view, media included.
        // The view returns the rows of app.user_id, which is set for this transaction only.
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT set_config('app.user_id', {userId}, true)");
        var cards = await db.Database.SqlQuery<CardRow>($"""
            SELECT id AS "Id", collection_id AS "CollectionId", key AS "Key", value_without_media AS "Value", card_type AS "CardType",
                   is_favorite AS "IsFavorite", is_archived AS "IsArchived", rank AS "Rank", version AS "Version",
                   created_at AS "CreatedAt", updated_at AS "UpdatedAt"
            FROM collections_read.cards_v1 WHERE id = ANY({ids})
            """).ToListAsync();

        return cards.OrderBy(c => Array.IndexOf(ids, c.Id)).Select(c => c.ToResponse()).ToList();
    }

    private sealed record CardRow(string Id, string CollectionId, string Key, JsonElement? Value, string CardType,
        bool IsFavorite, bool IsArchived, string Rank, long Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
    {
        public CardResponse ToResponse() => new()
        {
            Id = Id, CollectionId = CollectionId, Key = Key, Value = Value!, CardType = Enum.Parse<CardType>(CardType),
            IsFavorite = IsFavorite, IsArchived = IsArchived, Rank = Rank, Version = Version, CreatedAt = CreatedAt, UpdatedAt = UpdatedAt
        };
    }
}
