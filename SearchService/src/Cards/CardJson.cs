using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SaveApp.Search.Cards;

/// <summary>How cards are read from events, and how JSON values are written into a card's text.</summary>
public static class CardJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        // Keeps Hebrew as letters: the default encoder writes each one as \uXXXX.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() } // enums travel by name
    };
}
