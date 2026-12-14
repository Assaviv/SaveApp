using System.Text.Json;
using CollectionsDB.Api.Mapping;
using CollectionsDB.Application.Sync;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Api;

public class CollectionMapperTests
{
    [Fact]
    public void CardRequest_ToDomain_CopiesFields()
    {
        var value = JsonDocument.Parse("\"Rex\"").RootElement;
        var request = new CardRequest
        {
            Id = "card-1", Key = "Dog", Value = value, CardType = CardType.STORY,
            IsFavorite = true, IsArchived = true, Rank = "a0"
        };

        var card = request.ToDomain();

        Assert.Equal("card-1", card.Id);
        Assert.Equal("Dog", card.Key);
        Assert.Equal("Rex", card.Value!.Value.GetString());
        Assert.Equal(CardType.STORY, card.CardType);
        Assert.True(card.IsFavorite);
        Assert.True(card.IsArchived);
        Assert.Equal("a0", card.Rank);
    }

    [Fact]
    public void CardRequest_ToDomain_DefaultsOptionalFields()
    {
        var card = new CardRequest { Key = "k", CardType = CardType.KEY_VALUE }.ToDomain();

        Assert.True(Guid.TryParse(card.Id, out _));
        Assert.Null(card.Value);
        Assert.False(card.IsFavorite);
        Assert.False(card.IsArchived);
        Assert.Equal("", card.Rank);
    }

    [Fact]
    public void CreateCollectionRequest_ToDomain_IsAlwaysNormal_KindIsNotTakenFromTheClient()
    {
        var collection = new CreateCollectionRequest { Id = "c1", Title = "T", Description = "D", Emoji = "🐶" }.ToDomain();

        Assert.Equal("c1", collection.Id);
        Assert.Equal("T", collection.Title);
        Assert.Equal("D", collection.Description);
        Assert.Equal("🐶", collection.Emoji);
        Assert.Equal(CollectionKind.NORMAL, collection.Kind);
    }

    [Fact]
    public void Collection_ToResponse_IncludesCardsVersionAndOrdinal()
    {
        var collection = new Collection
        {
            Id = "c1", UserId = "secret-user", Title = "T", Description = "D", Emoji = "📚",
            Kind = CollectionKind.INBOX, Version = 7, Ordinal = 3,
            Cards = [new Card { Id = "k1", CollectionId = "c1", Key = "a", Rank = "a0", Version = 5 }]
        };

        var response = collection.ToResponse();

        Assert.Equal("c1", response.Id);
        Assert.Equal(CollectionKind.INBOX, response.Kind);
        Assert.Equal(7, response.Version);
        Assert.Equal(3, response.Ordinal);
        var card = Assert.Single(response.Cards);
        Assert.Equal("k1", card.Id);
        Assert.Equal(5, card.Version);
        Assert.DoesNotContain("secret-user", JsonSerializer.Serialize(response));
    }

    [Fact]
    public void Collection_ToMetadataResponse_CopiesMetadata()
    {
        var collection = new Collection { Id = "c1", Title = "T", Description = "D", Emoji = "📚", Version = 2, Ordinal = 9 };

        var response = collection.ToMetadataResponse();

        Assert.Equal(("c1", "T", "D", "📚", 2L, 9L),
            (response.Id, response.Title, response.Description, response.Emoji, response.Version, response.Ordinal));
    }
}

public class SyncMapperTests
{
    [Theory]
    [InlineData("card", TombstoneKind.CARD)]
    [InlineData("collection", TombstoneKind.COLLECTION)]
    public void Tombstone_ToResponse_ParsesTheLowerCaseKind(string stored, TombstoneKind expected)
    {
        var response = new Tombstone { Kind = stored, EntityId = "e1", CollectionId = "c1", Version = 4 }.ToResponse();

        Assert.Equal(expected, response.Kind);
        Assert.Equal("e1", response.Id);
        Assert.Equal("c1", response.CollectionId);
        Assert.Equal(4, response.Version);
    }

    [Fact]
    public void Changes_ToResponse_MapsEveryList()
    {
        var changes = new Changes(
            10, true, false,
            [new Collection { Id = "c1", Title = "T", Description = "D" }],
            [new Card { Id = "k1", CollectionId = "c1", Key = "a" }],
            [new Tombstone { Kind = "card", EntityId = "k2", CollectionId = "c1", Version = 9 }]);

        var response = changes.ToResponse();

        Assert.Equal(10, response.Version);
        Assert.True(response.HasMore);
        Assert.False(response.Reset);
        Assert.Equal("c1", Assert.Single(response.Collections).Id);
        Assert.Equal("k1", Assert.Single(response.Cards).Id);
        Assert.Equal("k2", Assert.Single(response.Deleted).Id);
    }
}
