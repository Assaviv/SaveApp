using SaveApp.Users;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Persistence.Repositories;
using SaveApp.Contracts;

namespace CollectionsDB.Application.Collections;

public sealed class CollectionsService(
    ICollectionsRepository repository,
    ICurrentUser currentUser,
    ILogger<CollectionsService> logger) : ICollectionsService
{
    private string InboxIdOfCurrentUser => InboxId.For(currentUser.UserId);

    public Task<Collection?> GetCollectionAsync(string id) => repository.GetCollectionAsync(id);

    public Task CreateCollectionAsync(Collection collection)
    {
        ApplyKind(collection);
        return repository.CreateCollectionAsync(collection);
    }

    public async Task<Collection> EnsureInboxAsync()
    {
        var id = InboxIdOfCurrentUser;
        var inbox = new Collection
        {
            Id = id,
            Kind = CollectionKind.INBOX,
            Title = "Inbox",
            Description = "New and shared cards land here until you move them to a collection.",
            Emoji = "📥",
        };

        if (!await repository.CollectionExistsAsync(id) && await repository.TryCreateInboxAsync(inbox))
        {
            logger.LogInformation("Created inbox {InboxId}", id);
        }

        return inbox;
    }

    public Task<bool> MoveCardAsync(string cardId, string targetCollectionId, string rank) =>
        repository.MoveCardAsync(cardId, targetCollectionId, rank);

    public Task<bool> UpdateCollectionAsync(string id, string title, string description, string emoji) =>
        repository.UpdateCollectionAsync(id, title, description, emoji);

    public async Task<bool> RemoveCollectionAsync(string id)
    {
        if (id == InboxIdOfCurrentUser)
        {
            return false;
        }

        await repository.RemoveCollectionAsync(id);
        return true;
    }

    // Kind is never trusted from the client: only the user's own inbox id is an inbox.
    private void ApplyKind(Collection collection) =>
        collection.Kind = collection.Id == InboxIdOfCurrentUser ? CollectionKind.INBOX : CollectionKind.NORMAL;

    public Task CreateCardAsync(string collectionId, Card card) => repository.CreateCardAsync(collectionId, card);

    public Task DeleteCardAsync(string collectionId, string cardId) => repository.DeleteCardAsync(collectionId, cardId);

    public Task<bool> UpdateCardAsync(string collectionId, Card card) => repository.UpdateCardAsync(collectionId, card);
}
