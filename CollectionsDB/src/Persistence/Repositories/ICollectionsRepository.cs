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

    /// <summary>Updates the content of the card with this id, in whatever collection it is now. Returns false when it doesn't exist.</summary>
    public Task<bool> UpdateCardAsync(string collectionId, Card card);

    public Task RemoveCollectionAsync(string collectionId);

    /// <summary>Deletes the card with this id, in whatever collection it is now. A missing card is a no-op.</summary>
    public Task DeleteCardAsync(string collectionId, string cardId);

    /// <summary>
    /// Moves a card (same id) to the target collection at <paramref name="rank"/>.
    /// Same collection + rank = reorder.
    /// </summary>
    public Task<bool> MoveCardAsync(string cardId, string targetCollectionId, string rank);
}
