using CollectionsService.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Persistence;

[Collection(PostgresCollection.Name)]
public class CollectionsRepositoryTests(PostgresFixture fixture)
{
    [Fact]
    public async Task CreateCollection_SameIdAgain_IsANoOp()
    {
        await using var scope = fixture.As(Data.NewUser());
        var id = Data.NewId();

        await scope.Collections.CreateCollectionAsync(Data.Collection(id, "First"));
        await scope.Collections.CreateCollectionAsync(Data.Collection(id, "Replayed"));

        Assert.Equal("First", (await scope.Collections.GetCollectionAsync(id))!.Title);
    }

    [Fact]
    public async Task CreateCard_SameIdAgain_IsANoOp()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        var id = Data.NewId();

        await scope.Collections.CreateCardAsync(collection.Id, Data.Card("First", "1", id: id));
        await scope.Collections.CreateCardAsync(collection.Id, Data.Card("Replayed", "2", id: id));

        Assert.Equal("First", Assert.Single((await scope.Collections.GetCollectionAsync(collection.Id))!.Cards).Key);
    }

    [Fact]
    public async Task CreateCard_MissingCollection_IsANoOp()
    {
        await using var scope = fixture.As(Data.NewUser());

        await scope.Collections.CreateCardAsync(Data.NewId(), Data.Card("Orphan", "x"));

        Assert.False(await scope.Db.Cards.AnyAsync());
    }

    [Fact]
    public async Task GetCollection_OrdersCardsByRankThenId_InByteOrder()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        // Byte order ("C"), like the client: upper case sorts before lower case. A linguistic collation would not.
        await scope.Collections.CreateCardAsync(collection.Id, Data.Card("third", "", rank: "a0", id: "a-tie"));
        await scope.Collections.CreateCardAsync(collection.Id, Data.Card("first", "", rank: "Zz"));
        await scope.Collections.CreateCardAsync(collection.Id, Data.Card("second", "", rank: "a0", id: "B-tie"));

        var cards = (await scope.Collections.GetCollectionAsync(collection.Id))!.Cards;

        Assert.Equal(["first", "second", "third"], cards.Select(c => c.Key));
    }

    [Fact]
    public async Task UpdateCard_ChangesContent_KeepsRank()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        var card = Data.Card("Dog", "Rex", rank: "a5");
        await scope.Collections.CreateCardAsync(collection.Id, card);

        var updated = await scope.Collections.UpdateCardAsync(collection.Id, Data.Card("Dog", "Max", rank: "zz", id: card.Id));

        Assert.True(updated);
        await using var fresh = fixture.As(scope.UserId);
        var stored = Assert.Single((await fresh.Collections.GetCollectionAsync(collection.Id))!.Cards);
        Assert.Equal("Max", stored.Value!.Value.GetString());
        Assert.Equal("a5", stored.Rank);
    }

    [Fact]
    public async Task UpdateCard_MovedByAnotherDevice_KeepsItsNewCollectionAndRank()
    {
        var (scope, source, target, cardId) = await WithMovedCardAsync();
        await using var _ = scope;

        Assert.True(await scope.Collections.UpdateCardAsync(source, Data.Card("Dog", "Max", rank: "zz", id: cardId)));

        await using var fresh = fixture.As(scope.UserId);
        Assert.Empty((await fresh.Collections.GetCollectionAsync(source))!.Cards);
        var stored = Assert.Single((await fresh.Collections.GetCollectionAsync(target))!.Cards);
        Assert.Equal(("Max", "m0"), (stored.Value!.Value.GetString(), stored.Rank));
    }

    [Fact]
    public async Task UpdateCard_Missing_ReturnsFalse()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);

        Assert.False(await scope.Collections.UpdateCardAsync(collection.Id, Data.Card("Dog", "Max")));
    }

    [Fact]
    public async Task DeleteCard_MovedByAnotherDevice_DeletesIt()
    {
        var (scope, source, target, cardId) = await WithMovedCardAsync();
        await using var _ = scope;

        await scope.Collections.DeleteCardAsync(source, cardId);

        Assert.False(await scope.Db.Cards.AnyAsync(c => c.Id == cardId));
        Assert.Equal(target, (await scope.Db.Tombstones.AsNoTracking().SingleAsync(t => t.EntityId == cardId)).CollectionId);
        Assert.Single(scope.Events.Published, e => e.Type == CollectionsEventType.CARD_DELETED && e.Deleted!.Id == cardId);
    }

    /// <summary>A card created in `Source`, then moved to `Target` at rank m0.</summary>
    private async Task<(UserScope Scope, string Source, string Target, string CardId)> WithMovedCardAsync()
    {
        var scope = fixture.As(Data.NewUser());
        var source = Data.Collection();
        var target = Data.Collection(title: "Target");
        await scope.Collections.CreateCollectionAsync(source);
        await scope.Collections.CreateCollectionAsync(target);
        var card = Data.Card("Dog", "Rex");
        await scope.Collections.CreateCardAsync(source.Id, card);
        Assert.True(await scope.Collections.MoveCardAsync(card.Id, target.Id, "m0"));
        return (scope, source.Id, target.Id, card.Id);
    }

    [Fact]
    public async Task MoveCard_ToAnotherCollection_KeepsItsId()
    {
        await using var scope = fixture.As(Data.NewUser());
        var source = Data.Collection();
        var target = Data.Collection(title: "Target");
        await scope.Collections.CreateCollectionAsync(source);
        await scope.Collections.CreateCollectionAsync(target);
        var card = Data.Card("Dog", "Rex");
        await scope.Collections.CreateCardAsync(source.Id, card);

        Assert.True(await scope.Collections.MoveCardAsync(card.Id, target.Id, "m0"));
        Assert.True(await scope.Collections.MoveCardAsync(card.Id, target.Id, "m0")); // outbox replay

        await using var fresh = fixture.As(scope.UserId);
        Assert.Empty((await fresh.Collections.GetCollectionAsync(source.Id))!.Cards);
        var moved = Assert.Single((await fresh.Collections.GetCollectionAsync(target.Id))!.Cards);
        Assert.Equal((card.Id, "m0"), (moved.Id, moved.Rank));
    }

    [Fact]
    public async Task MoveCard_MissingCardOrTarget_ReturnsFalse()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        var card = Data.Card("Dog", "Rex");
        await scope.Collections.CreateCardAsync(collection.Id, card);

        Assert.False(await scope.Collections.MoveCardAsync(Data.NewId(), collection.Id, "a"));
        Assert.False(await scope.Collections.MoveCardAsync(card.Id, Data.NewId(), "a"));
    }

    [Fact]
    public async Task RemoveCollection_CascadesToCards()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        await scope.Collections.CreateCardAsync(collection.Id, Data.Card("Dog", "Rex"));

        await scope.Collections.RemoveCollectionAsync(collection.Id);

        Assert.False(await scope.Db.Collections.AnyAsync());
        Assert.False(await scope.Db.Cards.AnyAsync());
    }

    [Fact]
    public async Task TryCreateInbox_ASecondInbox_ReturnsFalse_AndTheContextStaysUsable()
    {
        await using var scope = fixture.As(Data.NewUser());
        var first = Data.Collection(title: "Inbox");
        first.Kind = CollectionKind.INBOX;
        var second = Data.Collection(title: "Inbox 2");
        second.Kind = CollectionKind.INBOX;

        Assert.True(await scope.Collections.TryCreateInboxAsync(first));
        Assert.False(await scope.Collections.TryCreateInboxAsync(second)); // the one-inbox-per-user unique index

        Assert.True(await scope.Collections.CollectionExistsAsync(first.Id));
        Assert.Equal(1, await scope.Db.Collections.CountAsync());
    }
}
