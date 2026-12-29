using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SaveApp.Contracts;

namespace SaveApp.Search.Cards;

/// <summary>
/// The text a card is found by (what gets embedded). An IMAGE is only its key and an AUDIO card is its key plus its
/// artist and album ("Song · Artist · Album"), never src or cover.
/// </summary>
public static class CardText
{
    public static string For(CardResponse card) => card.CardType switch
    {
        CardType.IMAGE => card.Key,
        CardType.AUDIO => AudioText(card),
        _ => $"{card.Key}: {ValueText(card.Value)}",
    };

    /// <summary>Tells whether a card's text changed without storing the text.</summary>
    public static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    // Objects and arrays are rewritten compactly: jsonb adds spaces, so the JSON of a card read back from the database
    // would hash differently from the JSON the client sent, and its next move would embed it again.
    private static string ValueText(object? value) => value switch
    {
        JsonElement { ValueKind: JsonValueKind.Object or JsonValueKind.Array } json => JsonSerializer.Serialize(json, CardJson.Options),
        _ => value?.ToString() ?? "",
    };

    private static string AudioText(CardResponse card)
    {
        var audio = ReadAudio(card.Value);
        return string.Join(" · ", new[] { card.Key, audio?.Artist, audio?.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    // A malformed or non-object value counts as no tags.
    private static AudioCardValue? ReadAudio(object? value)
    {
        if (value is not JsonElement { ValueKind: JsonValueKind.Object } json) return null;
        try { return json.Deserialize<AudioCardValue>(); }
        catch (JsonException) { return null; }
    }
}
