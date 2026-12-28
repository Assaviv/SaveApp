using SaveApp.Users;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Persistence.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SaveApp.Contracts;
using Service = CollectionsDB.Application.Collections.CollectionsService;

namespace CollectionsService.Tests.Application;

public class CollectionsServiceTests
{
    private const string UserId = "user-1";
    private static readonly string Inbox = InboxId.For(UserId);

    private readonly ICollectionsRepository _repository = Substitute.For<ICollectionsRepository>();

    private Service CreateService()
    {
        var user = Substitute.For<ICurrentUser>();
        user.UserId.Returns(UserId);
        return new Service(_repository, user, NullLogger<Service>.Instance);
    }

    [Fact]
    public async Task CreateCollection_IsNormal_EvenIfTheClientClaimsInbox()
    {
        var collection = new Collection { Id = Guid.NewGuid().ToString(), Kind = CollectionKind.INBOX };

        await CreateService().CreateCollectionAsync(collection);

        Assert.Equal(CollectionKind.NORMAL, collection.Kind);
        await _repository.Received(1).CreateCollectionAsync(collection);
    }

    [Fact]
    public async Task CreateCollection_WithTheUsersInboxId_IsTheInbox()
    {
        var collection = new Collection { Id = Inbox };

        await CreateService().CreateCollectionAsync(collection);

        Assert.Equal(CollectionKind.INBOX, collection.Kind);
    }

    [Fact]
    public async Task CreateCollection_WithAnotherUsersInboxId_IsNormal()
    {
        var collection = new Collection { Id = InboxId.For("someone-else") };

        await CreateService().CreateCollectionAsync(collection);

        Assert.Equal(CollectionKind.NORMAL, collection.Kind);
    }

    [Fact]
    public async Task EnsureInbox_Missing_CreatesIt()
    {
        _repository.CollectionExistsAsync(Inbox).Returns(false);
        _repository.TryCreateInboxAsync(Arg.Any<Collection>()).Returns(true);

        var inbox = await CreateService().EnsureInboxAsync();

        Assert.Equal(Inbox, inbox.Id);
        Assert.Equal(CollectionKind.INBOX, inbox.Kind);
        await _repository.Received(1).TryCreateInboxAsync(Arg.Is<Collection>(c => c.Id == Inbox && c.Kind == CollectionKind.INBOX));
    }

    [Fact]
    public async Task EnsureInbox_Existing_DoesNotCreate()
    {
        _repository.CollectionExistsAsync(Inbox).Returns(true);

        var inbox = await CreateService().EnsureInboxAsync();

        Assert.Equal(Inbox, inbox.Id);
        await _repository.DidNotReceive().TryCreateInboxAsync(Arg.Any<Collection>());
    }

    [Fact]
    public async Task RemoveCollection_Inbox_IsRefused()
    {
        var removed = await CreateService().RemoveCollectionAsync(Inbox);

        Assert.False(removed);
        await _repository.DidNotReceive().RemoveCollectionAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task RemoveCollection_Normal_IsRemoved()
    {
        var id = Guid.NewGuid().ToString();

        var removed = await CreateService().RemoveCollectionAsync(id);

        Assert.True(removed);
        await _repository.Received(1).RemoveCollectionAsync(id);
    }

    [Fact]
    public async Task UpdateCard_Missing_ReturnsFalse()
    {
        _repository.UpdateCardAsync("col", Arg.Any<Card>()).Returns(false);

        Assert.False(await CreateService().UpdateCardAsync("col", new Card { Key = "k" }));
    }

    [Fact]
    public async Task MoveCard_PassesArgumentsInRepositoryOrder()
    {
        _repository.MoveCardAsync("card", "target", "a1").Returns(true);

        Assert.True(await CreateService().MoveCardAsync("card", "target", "a1"));
    }
}
