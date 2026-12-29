using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SaveApp.Contracts;

namespace SaveApp.Search.Embeddings;

public static class CardText
{
    // The card's text, used for its embedding and the RAG answer prompt. Excludes Id so the random
    // Guid doesn't pollute the vector. A media value holds data or links, so an IMAGE is only its key
    // and an AUDIO card is its key plus its artist and album ("Song · Artist · Album"), never src or cover.
    public static string ToText(this CardResponse card) => card.CardType switch
    {
        CardType.IMAGE => card.Key,
        CardType.AUDIO => AudioText(card),
        _ => $"{card.Key}: {card.Value}",
    };

    /// <summary>Tells whether a card's text changed, without storing the text.</summary>
    public static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    private static string AudioText(CardResponse card)
    {
        var audio = ReadAudio(card.Value);
        return string.Join(" · ", new[] { card.Key, audio?.Artist, audio?.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    // A malformed or non-object value counts as no tags.
    private static AudioCardValue? ReadAudio(object? cardValue)
    {
        if (cardValue is not JsonElement { ValueKind: JsonValueKind.Object } value) return null;
        try { return value.Deserialize<AudioCardValue>(); }
        catch (JsonException) { return null; }
    }
}
