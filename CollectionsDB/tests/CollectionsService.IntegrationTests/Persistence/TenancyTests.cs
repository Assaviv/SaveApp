using CollectionsService.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace CollectionsService.IntegrationTests.Persistence;

/// <summary>The query filters and owner stamping in CollectionsDBContext: one user never reaches another's rows.</summary>
[Collection(PostgresCollection.Name)]
public class TenancyTests(PostgresFixture fixture)
{
    private async Task<(string CollectionId, string CardId)> SeedAsync(string userId)
    {
        await using var owner = fixture.As(userId);
        var collection = Data.Collection();
        var card = Data.Embedded(Data.Card("Dog", "Rex"));
        await owner.Collections.CreateCollectionAsync(collection);
        await owner.Collections.CreateCardAsync(collection.Id, card);
        return (collection.Id, card.Id);
    }

    [Fact]
    public async Task OwnerIsStampedFromTheCurrentUser_NotFromTheEntity()
    {
        var user = Data.NewUser();
        await using var scope = fixture.As(user);
        var collection = Data.Collection();
        collection.UserId = "someone-else";

        await scope.Collections.CreateCollectionAsync(collection);

        Assert.Equal(user, await fixture.ScalarAsync<string>(
            """SELECT "UserId" FROM collections.collections WHERE "Id" = $1""", collection.Id));
    }

    [Fact]
    public async Task CardsAndEmbeddings_CarryTheirOwner()
    {
        var user = Data.NewUser();
        var (_, cardId) = await SeedAsync(user);

        Assert.Equal(user, await fixture.ScalarAsync<string>("""SELECT "UserId" FROM collections.cards WHERE "Id" = $1""", cardId));
        Assert.Equal(user, await fixture.ScalarAsync<string>("""SELECT "UserId" FROM collections.card_embeddings WHERE "CardId" = $1""", cardId));
    }

    [Fact]
    public async Task AnotherUser_CannotReadTheCollectionOrItsCards()
    {
        var (collectionId, cardId) = await SeedAsync(Data.NewUser());
        await using var other = fixture.As(Data.NewUser());

        Assert.Null(await other.Collections.GetCollectionAsync(collectionId));
        Assert.False(await other.Collections.CollectionExistsAsync(collectionId));
        Assert.False(await other.Db.Cards.AnyAsync(c => c.Id == cardId));
        Assert.False(await other.Db.CardEmbeddings.AnyAsync(e => e.CardId == cardId));
    }

    [Fact]
    public async Task AnotherUser_CannotChangeOrDeleteIt()
    {
        var owner = Data.NewUser();
        var (collectionId, cardId) = await SeedAsync(owner);
        await using (var other = fixture.As(Data.NewUser()))
        {
            Assert.False(await other.Collections.UpdateCollectionAsync(collectionId, "Hacked", "", "💀"));
            Assert.False(await other.Collections.UpdateCardAsync(collectionId, Data.Card("Hacked", "x", id: cardId)));
            Assert.False(await other.Collections.MoveCardAsync(cardId, collectionId, "z"));
            await other.Collections.DeleteCardAsync(collectionId, cardId);
            await other.Collections.RemoveCollectionAsync(collectionId);
        }

        await using var scope = fixture.As(owner);
        var collection = await scope.Collections.GetCollectionAsync(collectionId);
        Assert.Equal("Pets", collection!.Title);
        Assert.Equal("Dog", Assert.Single(collection.Cards).Key);
    }

    [Fact]
    public async Task AnotherUser_CannotAddACardToIt()
    {
        var (collectionId, _) = await SeedAsync(Data.NewUser());
        var intruder = Data.Card("Spam", "x");

        await using (var other = fixture.As(Data.NewUser()))
            await other.Collections.CreateCardAsync(collectionId, intruder);

        Assert.Equal(0L, await fixture.ScalarAsync<long>("""SELECT count(*) FROM collections.cards WHERE "Id" = $1""", intruder.Id));
    }

    [Fact]
    public async Task Search_RanksOnlyTheUsersOwnEmbeddings()
    {
        await SeedAsync(Data.NewUser()); // someone else's "Dog: Rex"
        await using var scope = fixture.As(Data.NewUser());

        Assert.Empty(await scope.Collections.SearchCardsAsync("dog rex"));
    }
}
