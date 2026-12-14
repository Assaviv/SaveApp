using System.Net;
using CollectionsDB.Application.Users;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Persistence.Repositories;
using CollectionsDB.Services.Embeddings;
using CollectionsService.Tests.Support;
using Microsoft.Extensions.Configuration;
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
    private FakeHttpHandler _embeddings = FakeHttpHandler.Json("""{"data":[{"embedding":[0.1,0.2,0.3]}]}""");

    private Service CreateService()
    {
        var user = Substitute.For<ICurrentUser>();
        user.UserId.Returns(UserId);
        var embeddingService = new EmbeddingService(new HttpClient(_embeddings), new ConfigurationBuilder().Build());
        return new Service(_repository, embeddingService, user, NullLogger<Service>.Instance);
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
    public async Task CreateCard_EmbedsTheCardText_WithTheDocumentPrefix()
    {
        var card = new Card { Key = "Dog", Value = System.Text.Json.JsonDocument.Parse("\"Rex\"").RootElement, CardType = CardType.KEY_VALUE };

        await CreateService().CreateCardAsync("col", card);

        Assert.Equal([0.1f, 0.2f, 0.3f], card.Embedding);
        Assert.Contains("search_document: Dog: Rex", _embeddings.LastBody);
        await _repository.Received(1).CreateCardAsync("col", card);
    }

    [Fact]
    public async Task CreateCard_EmbeddingFails_SavesTheCardWithoutOne()
    {
        _embeddings = FakeHttpHandler.Json("{}", HttpStatusCode.InternalServerError);
        var card = new Card { Key = "Dog", CardType = CardType.KEY_VALUE };

        await CreateService().CreateCardAsync("col", card);

        Assert.Null(card.Embedding);
        await _repository.Received(1).CreateCardAsync("col", card);
    }

    [Fact]
    public async Task UpdateCard_EmbeddingServiceDown_StillUpdates()
    {
        _embeddings = FakeHttpHandler.Throwing(new HttpRequestException("down"));
        _repository.UpdateCardAsync("col", Arg.Any<Card>()).Returns(true);
        var card = new Card { Key = "Dog", CardType = CardType.KEY_VALUE };

        var updated = await CreateService().UpdateCardAsync("col", card);

        Assert.True(updated);
        Assert.Null(card.Embedding);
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
