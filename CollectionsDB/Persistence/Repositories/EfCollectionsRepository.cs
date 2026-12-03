using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Persistence;
using CollectionsDB.Services.Embeddings;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace CollectionsDB.Persistence.Repositories;

/// <summary>
/// EF Core implementation of the collections API.
/// collections (1) -> (n) cards (1) -> (0..1) card_embeddings
/// </summary>
public sealed class EfCollectionsRepository(
    CollectionsDBContext db,
    EmbeddingService embeddingService) : ICollectionsRepository
{
    private const int EmbeddingDimensions = 768;

    // Cards come back ordered by (Rank, Id), embeddings are never loaded. Rank already has collation "C";
    // Id gets it here so ties break the same way as on the client (IndexedDB compares by code unit).
    private IQueryable<Collection> CollectionsWithCards => db.Collections
        .AsNoTracking()
        .Include(c => c.Cards.OrderBy(card => card.Rank).ThenBy(card => EF.Functions.Collate(card.Id, "C")));

    public Task<Collection?> GetCollectionAsync(string id) =>
        CollectionsWithCards.FirstOrDefaultAsync(c => c.Id == id);

    public Task<bool> CollectionExistsAsync(string id) =>
        db.Collections.AnyAsync(c => c.Id == id);

    public async Task<bool> TryCreateInboxAsync(Collection inbox)
    {
        db.Collections.Add(inbox);
        try
        {
            await db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another request created it first. Forget our copy so the context stays usable.
            db.Entry(inbox).State = EntityState.Detached;
            return false;
        }
    }

    // Metadata only. Idempotent: an existing ID is a no-op.
    public async Task CreateCollectionAsync(Collection newCollection)
    {
        if (await db.Collections.AnyAsync(c => c.Id == newCollection.Id))
        {
            return;
        }

        db.Collections.Add(newCollection);
        await db.SaveChangesAsync();
    }

    // Metadata only, never cards. The version trigger bumps the row, so delta sync carries the change.
    public async Task<bool> UpdateCollectionAsync(string id, string title, string description, string emoji) =>
        await db.Collections
            .Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Title, title)
                .SetProperty(c => c.Description, description)
                .SetProperty(c => c.Emoji, emoji)) > 0;

    public async Task RemoveCollectionAsync(string id) =>
        await db.Collections.Where(c => c.Id == id).ExecuteDeleteAsync(); // cards + embeddings cascade

    public async Task CreateCardAsync(string id, Card newCard)
    {
        if (!await db.Collections.AnyAsync(c => c.Id == id))
        {
            return;
        }

        if (await db.Cards.AnyAsync(c => c.Id == newCard.Id))
        {
            return;
        }

        newCard.CollectionId = id;
        db.Cards.Add(newCard);
        UpsertEmbedding(newCard);
        await db.SaveChangesAsync();
    }

    public async Task DeleteCardAsync(string collectionId, string cardId) =>
        await db.Cards
            .Where(c => c.CollectionId == collectionId && c.Id == cardId)
            .ExecuteDeleteAsync();

    public async Task<bool> MoveCardAsync(string cardId, string targetCollectionId, string rank)
    {
        var card = await db.Cards.FirstOrDefaultAsync(c => c.Id == cardId);
        if (card is null || !await db.Collections.AnyAsync(c => c.Id == targetCollectionId))
        {
            return false;
        }

        card.Rank = rank;                      // same target + rank again is a no-op: idempotent for outbox retries
        card.CollectionId = targetCollectionId;
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<List<Card>> SearchCardsAsync(string query, double maxDistance, int take)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        var embedding = await embeddingService.GetQueryEmbeddingAsync(query);
        if (embedding.Count != EmbeddingDimensions)
            throw new InvalidOperationException(
                $"Expected a {EmbeddingDimensions}-dimensional embedding, but received {embedding.Count} values.");

        var queryVector = new Vector(embedding.ToArray());

        // Exact nearest matches over this user's embeddings only (UserId index, no join), then load
        // just those cards by primary key.
        return await db.CardEmbeddings
            .AsNoTracking()
            .Select(e => new { e.CardId, Distance = e.Embedding.CosineDistance(queryVector) })
            .Where(x => x.Distance <= maxDistance)
            .OrderBy(x => x.Distance)
            .Take(take)
            .Join(db.Cards.AsNoTracking(), x => x.CardId, c => c.Id, (x, c) => new { Card = c, x.Distance })
            .OrderBy(x => x.Distance)
            .Select(x => x.Card)
            .ToListAsync();
    }

    private void UpsertEmbedding(Card card)
    {
        if (card.Embedding is null)
        {
            return;
        }

        if (card.Embedding.Count != EmbeddingDimensions)
        {
            throw new InvalidOperationException(
                $"Expected a {EmbeddingDimensions}-dimensional embedding, but received {card.Embedding.Count} values.");
        }

        var vector = new Vector(card.Embedding.ToArray());
        var existing = db.CardEmbeddings.Find(card.Id);

        if (existing is null)
        {
            db.CardEmbeddings.Add(new CardEmbedding { CardId = card.Id ?? throw new Exception("Null ID"), Embedding = vector });
        }
        else
        {
            existing.Embedding = vector;
        }
    }

    public async Task<bool> UpdateCardAsync(string collectionId, Card updatedCard)
    {
        var current = await db.Cards.FirstOrDefaultAsync(c => c.Id == updatedCard.Id && c.CollectionId == collectionId);
        if (current is null)
        {
            return false;
        }

        updatedCard.CollectionId = collectionId;
        updatedCard.Rank = current.Rank;                       // content only: the rank changes through move
        db.Entry(current).CurrentValues.SetValues(updatedCard);
        UpsertEmbedding(updatedCard);                          // no-op if no new embedding was supplied
        await db.SaveChangesAsync();
        return true;
    }
}
