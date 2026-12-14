using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Support;

/// <summary>Fresh ids and entities, so tests never collide in the shared database.</summary>
public static class Data
{
    public static string NewUser() => $"user-{Guid.NewGuid()}";

    public static string NewId() => Guid.NewGuid().ToString();

    public static Collection Collection(string? id = null, string title = "Pets") =>
        new() { Id = id ?? NewId(), Title = title, Description = "", Emoji = "🐶" };

    public static Card Card(string key, string value, string rank = "a0", string? id = null, CardType type = CardType.KEY_VALUE) =>
        new()
        {
            Id = id ?? NewId(),
            Key = key,
            Value = JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement,
            CardType = type,
            Rank = rank,
        };

    /// <summary>A card carrying the fake embedding of its text, as CollectionsService would set it.</summary>
    public static Card Embedded(Card card)
    {
        card.Embedding = [.. FakeEmbeddingHandler.Embed(card.ToText())];
        return card;
    }
}
