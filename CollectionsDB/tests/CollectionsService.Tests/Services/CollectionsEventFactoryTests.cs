using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;
using CollectionsDB.Services.Events;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Services;

/// <summary>Media is stripped, text never is, and Kafka is never handed an event it would refuse.</summary>
public class CollectionsEventFactoryTests
{
    private static Card Card(CardType type, object value, string key = "Key") => new()
    {
        Id = "card-1", CollectionId = "col-1", Key = key, CardType = type, Rank = "a0", Version = 7,
        Value = JsonSerializer.SerializeToElement(value),
        UpdatedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
    };

    // As CAP writes it (Program.cs).
    private static readonly JsonSerializerOptions Options = CapOptions();
    private static JsonSerializerOptions CapOptions()
    {
        var options = new JsonSerializerOptions();
        EventJson.Configure(options);
        return options;
    }

    private static string Json(CollectionsEvent e) => JsonSerializer.Serialize(e, Options);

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
    public void LongText_IsKeptWhole()
    {
        var text = new string('ש', CardText.MaxLength);
        var collection = new Collection { Id = "col-1", Title = text, Description = text, Emoji = "🐶" };

        var story = CollectionsEventFactory.ForCard(CollectionsEventType.CARD_UPDATED, Card(CardType.STORY, text, text), "u1");
        var audio = CollectionsEventFactory.ForCard(CollectionsEventType.CARD_UPDATED,
            Card(CardType.AUDIO, new { src = "data:audio/mpeg;base64,AAAA", artist = text }), "u1");
        var metadata = CollectionsEventFactory.ForCollection(CollectionsEventType.COLLECTION_UPDATED, collection, "u1");

        Assert.Equal(text, story.Card!.Key);
        Assert.Equal(text, story.Card.Value!.ToString());
        Assert.Null(story.ValueOmitted);
        Assert.Equal(text, ((JsonElement)audio.Card!.Value!).GetProperty("artist").GetString());
        Assert.Equal(text, metadata.Collection!.Title);
        Assert.Equal(text, metadata.Collection.Description);
        Assert.Null(metadata.ValueOmitted);
    }

    [Theory]
    [InlineData("ש")]    // as is, not \\u05E9
    [InlineData("'")]
    [InlineData("\"")]
    [InlineData("\u0001")]
    [InlineData("\u2028")]
    [InlineData("😀")]   // 2 chars, 12 bytes
    public void TheMostTextTheApiAccepts_FitsInKafkasDefaultLimit(string character)
    {
        const int producerLimit = 1_000_000;                             // librdkafka's message.max.bytes
        var text = string.Concat(Enumerable.Repeat(character, CardText.MaxLength / character.Length));
        var card = Card(CardType.STORY, text, "");
        card.Rank = text;
        var collection = new Collection { Id = "col-1", Title = text, Description = "", Emoji = "" };

        var cardJson = Json(CollectionsEventFactory.ForCard(CollectionsEventType.CARD_CREATED, card, "u1"));
        var collectionJson = Json(CollectionsEventFactory.ForCollection(CollectionsEventType.COLLECTION_CREATED, collection, "u1"));

        Assert.Equal(CardText.MaxLength, CardText.Length(card));
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(cardJson), 0, producerLimit - 10_000);   // room for CAP's headers
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(collectionJson), 0, producerLimit - 10_000);
    }

    [Fact]
    public void UnsetEventFields_AreLeftOut_ButANullCardValueStays()
    {
        using var json = JsonDocument.Parse(Json(CollectionsEventFactory.ForCard(
            CollectionsEventType.CARD_CREATED, Card(CardType.IMAGE, "data:image/png;base64,AAAA"), "u1")));
        using var plain = JsonDocument.Parse(Json(CollectionsEventFactory.ForCard(
            CollectionsEventType.CARD_CREATED, Card(CardType.KEY_VALUE, "Rex"), "u1")));

        Assert.Equal(["eventId", "type", "userId", "version", "occurredAt", "card", "valueOmitted"],
            json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("card").GetProperty("value").ValueKind);
        Assert.False(plain.RootElement.TryGetProperty("valueOmitted", out _));
        Assert.Equal("CARD_CREATED", json.RootElement.GetProperty("type").GetString());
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
