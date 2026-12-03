using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;

namespace CollectionsDB.Persistence.Repositories;

public interface ICollectionsRepository
{
    public Task CreateCollectionAsync(Collection newCollection);
    public Task CreateCardAsync(string collectionId, Card newCard);

    public Task<bool> CollectionExistsAsync(string collectionId);

    /// <summary>Creates the inbox; returns false if it already existed (e.g. a concurrent request won).</summary>
    public Task<bool> TryCreateInboxAsync(Collection inbox);

    public Task<Collection?> GetCollectionAsync(string collectionId);

    /// <summary>Updates the metadata only (never cards). Returns false when the collection doesn't exist.</summary>
    public Task<bool> UpdateCollectionAsync(string collectionId, string title, string description, string emoji);
    public Task<bool> UpdateCardAsync(string collectionId, Card card);

    public Task RemoveCollectionAsync(string collectionId);
    public Task DeleteCardAsync(string collectionId, string cardId);

    /// <summary>
    /// Moves a card (same id, so its embedding follows) to the target collection at <paramref name="rank"/>.
    /// Same collection + rank = reorder.
    /// </summary>
    public Task<bool> MoveCardAsync(string cardId, string targetCollectionId, string rank);

    public Task<List<Card>> SearchCardsAsync(string query, double maxDistance = 0.5, int take = 3);
}
