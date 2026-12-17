using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;
using CollectionsDB.Services.Events;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Services;

/// <summary>The size guard: Kafka must never be handed an event it would refuse (CAP would retry it for nothing).</summary>
public class CollectionsEventFactoryTests
{
    private static Card Card(CardType type, object value, string key = "Key") => new()
    {
        Id = "card-1", CollectionId = "col-1", Key = key, CardType = type, Rank = "a0", Version = 7,
        Value = JsonSerializer.SerializeToElement(value),
        UpdatedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
    };

    private static string Json(CollectionsEvent e) => JsonSerializer.Serialize(e);

    [Fact]
    public void AnOrdinaryCard_IsCopiedWhole_WithItsVersionAndTime()
    {
        var e = CollectionsEventFactory.ForCard(CollectionsEventType.CARD_CREATED, Card(CardType.KEY_VALUE, "Rex", "Dog"), "u1");

        Assert.Equal(CollectionsEventType.CARD_CREATED, e.Type);
        Assert.Equal("u1", e.UserId);
        Assert.Equal(7, e.Version);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), e.OccurredAt);
        Assert.Equal("Dog", e.Card!.Key);
        Assert.Equal("Rex", e.Card.Value!.ToString());
        Assert.Null(e.ValueOmitted);
        Assert.NotEqual(Guid.Empty, e.EventId);
    }

    [Fact]
    public void AnImageDataUrl_IsDropped_AndMarked()
    {
        var e = CollectionsEventFactory.ForCard(CollectionsEventType.CARD_CREATED, Card(CardType.IMAGE, "data:image/png;base64,AAAA"), "u1");

        Assert.Null(e.Card!.Value);
        Assert.True(e.ValueOmitted);
    }

    [Fact]
    public void AnImageLink_IsKept()
    {
        var e = CollectionsEventFactory.ForCard(CollectionsEventType.CARD_CREATED, Card(CardType.IMAGE, "https://x.test/a.png"), "u1");

        Assert.Equal("https://x.test/a.png", e.Card!.Value!.ToString());
        Assert.Null(e.ValueOmitted);
    }

    [Fact]
    public void AnAudioCard_LosesOnlyItsDataUrls()
    {
        var value = new { src = "data:audio/mpeg;base64,AAAA", cover = "data:image/jpeg;base64,BBBB", artist = "Band", album = "LP" };

        var e = CollectionsEventFactory.ForCard(CollectionsEventType.CARD_CREATED, Card(CardType.AUDIO, value), "u1");

        var json = Json(e);
        Assert.DoesNotContain("data:", json);
        Assert.Contains("\"artist\":\"Band\"", json);
        Assert.Contains("\"album\":\"LP\"", json);
        Assert.True(e.ValueOmitted);
    }

    [Fact]
    public void AValueOverTheLimit_IsDropped()
    {
        var e = CollectionsEventFactory.ForCard(CollectionsEventType.CARD_UPDATED,
            Card(CardType.STORY, new string('x', CollectionsEventFactory.MaxValueBytes + 1)), "u1");

        Assert.Null(e.Card!.Value);
        Assert.True(e.ValueOmitted);
    }

    [Fact]
    public void ALongKey_IsCut_WithoutSplittingASurrogatePair()
    {
        var key = new string('a', CollectionsEventFactory.MaxTextChars - 1) + "😀" + "tail";

        var e = CollectionsEventFactory.ForCard(CollectionsEventType.CARD_CREATED, Card(CardType.KEY_VALUE, "v", key), "u1");

        Assert.Equal(CollectionsEventFactory.MaxTextChars - 1, e.Card!.Key.Length);
        Assert.True(e.ValueOmitted);
    }

    [Fact]
    public void ACollection_HasItsMetadata_NoCards()
    {
        var collection = new Collection { Id = "col-1", Title = "Pets", Description = "d", Emoji = "🐶", Version = 3 };

        var e = CollectionsEventFactory.ForCollection(CollectionsEventType.COLLECTION_UPDATED, collection, "u1");

        Assert.Equal("Pets", e.Collection!.Title);
        Assert.Equal(3, e.Version);
        Assert.DoesNotContain("\"cards\"", Json(e));
    }

    [Theory]
    [InlineData("card", CollectionsEventType.CARD_DELETED)]
    [InlineData("collection", CollectionsEventType.COLLECTION_DELETED)]
    public void ATombstone_GivesTheDeleteEvent_WithItsVersion_InUtc(string kind, CollectionsEventType type)
    {
        var tombstone = new Tombstone { Kind = kind, EntityId = "x", Version = 9, DeletedAt = new DateTime(2026, 12, 1, 10, 0, 0) };

        var e = CollectionsEventFactory.ForDeleted(tombstone, "u1");

        Assert.Equal(type, e.Type);
        Assert.Equal(9, e.Version);
        Assert.Equal("x", e.Deleted!.Id);
        Assert.Equal(TimeSpan.Zero, e.OccurredAt.Offset);
        Assert.Equal(10, e.OccurredAt.Hour);
    }
}
