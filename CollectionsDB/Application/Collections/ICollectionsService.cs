using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;

namespace CollectionsDB.Application.Collections;

public interface ICollectionsService
{
    Task<Collection?> GetCollectionAsync(string id);
    Task CreateCollectionAsync(Collection collection);
    Task<Collection> EnsureInboxAsync();
    Task<bool> MoveCardAsync(string cardId, string targetCollectionId, string rank);
    /// <summary>Updates title, description and emoji only. Returns false when the collection doesn't exist.</summary>
    Task<bool> UpdateCollectionAsync(string id, string title, string description, string emoji);
    /// <summary>Returns false when the collection is the user's inbox, which cannot be deleted.</summary>
    Task<bool> RemoveCollectionAsync(string id);
    Task CreateCardAsync(string collectionId, Card card);
    Task DeleteCardAsync(string collectionId, string cardId);
    Task<bool> UpdateCardAsync(string collectionId, Card card);
}
