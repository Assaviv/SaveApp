using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Persistence;
using CollectionsDB.Services.Embeddings;
using CollectionsDB.Services.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using SaveApp.Contracts;

namespace CollectionsDB.Persistence.Repositories;

/// <summary>
/// EF Core implementation of the collections API.
/// collections (1) -> (n) cards (1) -> (0..1) card_embeddings
/// Every write publishes its event(s) in the same transaction (<see cref="IEventPublisher"/>); a write that
/// changes nothing (an idempotent replay, a missing row) publishes nothing.
/// </summary>
public sealed class EfCollectionsRepository(
    CollectionsDBContext db,
    EmbeddingService embeddingService,
    IEventPublisher events) : ICollectionsRepository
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
        await using var tx = await events.BeginAsync();
        db.Collections.Add(inbox);
        try
        {
            await db.SaveChangesAsync();
            await events.PublishAsync(CollectionsEventType.COLLECTION_CREATED, inbox);
            await tx.CommitAsync();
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
        await using var tx = await events.BeginAsync();
        if (await db.Collections.AnyAsync(c => c.Id == newCollection.Id))
        {
            return;
        }

        db.Collections.Add(newCollection);
        await db.SaveChangesAsync();                           // reads back version / updated_at for the event
        await events.PublishAsync(CollectionsEventType.COLLECTION_CREATED, newCollection);
        await tx.CommitAsync();
    }

    // Metadata only, never cards. The version trigger bumps the row, so delta sync carries the change.
    public async Task<bool> UpdateCollectionAsync(string id, string title, string description, string emoji)
    {
        await using var tx = await events.BeginAsync();
        var updated = await db.Collections
            .Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Title, title)
                .SetProperty(c => c.Description, description)
                .SetProperty(c => c.Emoji, emoji)) > 0;
        if (!updated)
        {
            return false;
        }

        // The trigger stamped a new version; read the row back for the event.
        var collection = await db.Collections.AsNoTracking().FirstAsync(c => c.Id == id);
        await events.PublishAsync(CollectionsEventType.COLLECTION_UPDATED, collection);
        await tx.CommitAsync();
        return true;
    }

    // The FK cascade deletes the cards (and embeddings) inside Postgres, so the events come from the tombstones it
    // wrote: a CARD_DELETED per card and a COLLECTION_DELETED. Cards are matched by the tombstone's collection, not by
    // ids read before the delete, which would miss a card another request adds in between.
    public async Task RemoveCollectionAsync(string id)
    {
        await using var tx = await events.BeginAsync();
        var before = await LastTombstoneVersionAsync();
        if (await db.Collections.Where(c => c.Id == id).ExecuteDeleteAsync() == 0)
        {
            return;
        }

        var tombstones = await db.Tombstones.AsNoTracking()
            .Where(t => t.Version > before &&
                        ((t.Kind == "collection" && t.EntityId == id) || (t.Kind == "card" && t.CollectionId == id)))
            .OrderBy(t => t.Version)
            .ToListAsync();
        foreach (var tombstone in tombstones)
        {
            await events.PublishAsync(tombstone);
        }
        await tx.CommitAsync();
    }

    public async Task CreateCardAsync(string id, Card newCard)
    {
        await using var tx = await events.BeginAsync();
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
        await events.PublishAsync(CollectionsEventType.CARD_CREATED, newCard);
        await tx.CommitAsync();
    }

    public async Task DeleteCardAsync(string collectionId, string cardId)
    {
        await using var tx = await events.BeginAsync();
        var before = await LastTombstoneVersionAsync();
        if (await db.Cards.Where(c => c.CollectionId == collectionId && c.Id == cardId).ExecuteDeleteAsync() == 0)
        {
            return;
        }

        var tombstone = await db.Tombstones.AsNoTracking()
            .FirstAsync(t => t.Version > before && t.Kind == "card" && t.EntityId == cardId);
        await events.PublishAsync(tombstone);
        await tx.CommitAsync();
    }

    public async Task<bool> MoveCardAsync(string cardId, string targetCollectionId, string rank)
    {
        await using var tx = await events.BeginAsync();
        var card = await db.Cards.FirstOrDefaultAsync(c => c.Id == cardId);
        if (card is null || !await db.Collections.AnyAsync(c => c.Id == targetCollectionId))
        {
            return false;
        }

        if (card.Rank == rank && card.CollectionId == targetCollectionId)
        {
            return true;                       // same target + rank again is a no-op: idempotent for outbox retries
        }

        card.Rank = rank;
        card.CollectionId = targetCollectionId;
        await db.SaveChangesAsync();
        await events.PublishAsync(CollectionsEventType.CARD_MOVED, await SavedCardAsync(cardId));
        await tx.CommitAsync();
        return true;
    }

    // The card as stored, for its event. EF writes only the changed columns, so the tracked card can still hold old
    // values of columns another request changed since it was read. Our UPDATE locked the row: this read is final.
    private Task<Card> SavedCardAsync(string cardId) => db.Cards.AsNoTracking().FirstAsync(c => c.Id == cardId);

    // New tombstones always get a higher version (one per-user counter), so "version > before" finds this write's.
    private async Task<long> LastTombstoneVersionAsync() =>
        await db.Tombstones.MaxAsync(t => (long?)t.Version) ?? 0;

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
        await using var tx = await events.BeginAsync();
        var current = await db.Cards.FirstOrDefaultAsync(c => c.Id == updatedCard.Id && c.CollectionId == collectionId);
        if (current is null)
        {
            return false;
        }

        updatedCard.CollectionId = collectionId;
        updatedCard.Rank = current.Rank;                       // content only: the rank changes through move
        var entry = db.Entry(current);
        entry.CurrentValues.SetValues(updatedCard);
        // SetValues also copies what EF never writes (CreatedAt, Version, UpdatedAt: after-save Ignore). Put those back,
        // so the event carries the stored values and an unchanged card counts as unchanged.
        foreach (var property in entry.Properties.Where(p => p.IsModified &&
                     p.Metadata.GetAfterSaveBehavior() != PropertySaveBehavior.Save))
        {
            property.CurrentValue = property.OriginalValue;
            property.IsModified = false;
        }
        var changed = entry.State == EntityState.Modified; // EF sends no UPDATE (and no new version) otherwise
        UpsertEmbedding(updatedCard);                          // no-op if no new embedding was supplied
        await db.SaveChangesAsync();
        if (changed)
        {
            await events.PublishAsync(CollectionsEventType.CARD_UPDATED, await SavedCardAsync(current.Id));
        }
        await tx.CommitAsync();
        return true;
    }
}
