using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using SaveApp.Contracts;

namespace CollectionsDB.Domain.Cards;

/// <summary>
/// The text limit of a card or collection. Events carry all the text (search needs it), and this keeps every event
/// under Kafka's 1 MB: at worst (emoji) a char takes 6 bytes of JSON, so 900 KB. Base64 media doesn't count: events leave it out.
/// The clients check the same limit first (libs/data-access card-text.ts, ShareReceiverActivity.java), since a
/// refused change blocks their outbox. Change all three together.
/// </summary>
public static class CardText
{
    public const int MaxLength = 150_000;

    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Key plus value, without base64 media. A value that isn't a string counts as its JSON.</summary>
    public static int Length(Card card)
    {
        var value = WithoutMedia(card.CardType, card.Value, out _);
        return (card.Key?.Length ?? 0) + value?.ValueKind switch
        {
            null or JsonValueKind.Null or JsonValueKind.Undefined => 0,
            JsonValueKind.String => value.Value.GetString()!.Length,
            _ => value.Value.GetRawText().Length
        };
    }

    /// <summary>The value without base64 media: an IMAGE's data: URL becomes null, an AUDIO loses its data: src and cover.</summary>
    public static JsonElement? WithoutMedia(CardType type, JsonElement? value, out bool removed)
    {
        removed = false;
        if (value is not { } element) return null;

        if (type == CardType.IMAGE && element.ValueKind == JsonValueKind.String && IsDataUrl(element.GetString()))
        {
            removed = true;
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
                    removed = true;
                }
            }
            if (removed) return JsonSerializer.SerializeToElement(audio, Unescaped);
        }
        return element;
    }

    private static bool IsDataUrl(string? s) => s?.StartsWith("data:", StringComparison.Ordinal) == true;
}
