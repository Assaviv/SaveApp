using System.Text.Json;
using System.Text.Json.Nodes;
using CollectionsDB.Api.Mapping;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;
using SaveApp.Contracts;

namespace CollectionsDB.Services.Events;

/// <summary>
/// Builds the <see cref="CollectionsEvent"/> for a saved card or collection, or a tombstone. The entity has the
/// API's shape (the same mappers), minus base64 media and oversized text, so Kafka never refuses an event:
/// CAP would retry a refused event for nothing.
/// </summary>
public static class CollectionsEventFactory
{
    /// <summary>
    /// A card value over this many bytes of JSON is sent as null. Measured as CAP writes it, since the serializer
    /// escapes characters such as ' and &lt; and all non-ASCII text to 6 bytes each. With the text fields below, an
    /// event stays under the Kafka producer's 1,000,000 byte limit.
    /// </summary>
    public const int MaxValueBytes = 512 * 1024;

    /// <summary>Any other text field is cut to this many chars (at most 96 KB of escaped JSON).</summary>
    public const int MaxTextChars = 16 * 1024;

    public static CollectionsEvent ForCollection(CollectionsEventType type, Collection collection, string userId)
    {
        var omitted = false;
        var response = collection.ToMetadataResponse();
        response.Title = Cut(response.Title, ref omitted);
        response.Description = Cut(response.Description, ref omitted);
        response.Emoji = Cut(response.Emoji, ref omitted);
        return New(type, userId, collection.Version, collection.UpdatedAt, omitted, collection: response);
    }

    public static CollectionsEvent ForCard(CollectionsEventType type, Card card, string userId)
    {
        var omitted = false;
        var response = card.ToResponse();
        response.Key = Cut(response.Key, ref omitted);
        response.Rank = Cut(response.Rank, ref omitted);
        response.Value = EventValue(card.CardType, card.Value, ref omitted)!;
        return New(type, userId, card.Version, card.UpdatedAt, omitted, card: response);
    }

    public static CollectionsEvent ForDeleted(Tombstone tombstone, string userId) =>
        New(tombstone.Kind == "card" ? CollectionsEventType.CARD_DELETED : CollectionsEventType.COLLECTION_DELETED,
            userId, tombstone.Version, new DateTimeOffset(DateTime.SpecifyKind(tombstone.DeletedAt, DateTimeKind.Utc)),
            omitted: false, deleted: tombstone.ToResponse());

    private static CollectionsEvent New(CollectionsEventType type, string userId, long version, DateTimeOffset occurredAt,
        bool omitted, CollectionMetadataResponse? collection = null, CardResponse? card = null, DeletedResponse? deleted = null) => new()
    {
        EventId = Guid.NewGuid(),
        Type = type,
        UserId = userId,
        Version = version,
        OccurredAt = occurredAt,
        Collection = collection,
        Card = card,
        Deleted = deleted,
        ValueOmitted = omitted ? true : null
    };

    // IMAGE: a data: URL goes. AUDIO: data: src / cover go. Then anything still over MaxValueBytes goes.
    private static object? EventValue(CardType type, JsonElement? value, ref bool omitted)
    {
        if (value is not { } element) return null;

        if (type == CardType.IMAGE && element.ValueKind == JsonValueKind.String && IsDataUrl(element.GetString()))
        {
            omitted = true;
            return null;
        }

        if (type == CardType.AUDIO && element.ValueKind == JsonValueKind.Object)
        {
            var audio = JsonNode.Parse(element.GetRawText())!.AsObject();
            foreach (var field in new[] { "src", "cover" })
            {
                if (audio[field] is JsonValue v && v.TryGetValue<string>(out var s) && IsDataUrl(s))
                {
                    audio.Remove(field);
                    omitted = true;
                }
            }
            element = JsonSerializer.SerializeToElement(audio);
        }

        if (JsonSerializer.SerializeToUtf8Bytes(element).Length > MaxValueBytes)
        {
            omitted = true;
            return null;
        }
        return element;
    }

    private static bool IsDataUrl(string? s) => s?.StartsWith("data:", StringComparison.Ordinal) == true;

    private static string Cut(string text, ref bool omitted)
    {
        if (text is null || text.Length <= MaxTextChars) return text!;
        omitted = true;
        var length = char.IsHighSurrogate(text[MaxTextChars - 1]) ? MaxTextChars - 1 : MaxTextChars; // don't split a pair
        return text[..length];
    }
}
