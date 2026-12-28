using System.Text.Json;
using SaveApp.Contracts;
using SaveApp.Search.Cards;

namespace SaveApp.Search.Tests;

public class CardTextTests
{
    private static string Text(CardType type, string key, string? value) => CardText.For(new CardResponse
    {
        CardType = type, Key = key, Value = value is null ? null! : JsonDocument.Parse(value).RootElement
    });

    [Theory]
    [InlineData(CardType.KEY_VALUE)]
    [InlineData(CardType.STORY)]
    [InlineData(CardType.SUBJECT)]
    [InlineData(CardType.LINK)]
    public void TextCard_IsKeyColonValue(CardType type) => Assert.Equal("Dog: Rex", Text(type, "Dog", "\"Rex\""));

    [Fact]
    public void NoValue_KeepsTheKey() => Assert.Equal("Dog: ", Text(CardType.KEY_VALUE, "Dog", null));

    [Fact]
    public void Checkbox_IsKeyColonTrueOrFalse() => Assert.Equal("Milk: True", Text(CardType.CHECKBOX, "Milk", "true"));

    // jsonb returns {"a": "x"} for {"a":"x"}: the stored card and the event must still give the same text.
    [Theory]
    [InlineData("""{"a":"שלום","b":[1,2]}""")]
    [InlineData("""{"a": "שלום", "b": [1, 2]}""")]
    public void JsonValue_DoesNotDependOnItsSpacing(string value) =>
        Assert.Equal("""List: {"a":"שלום","b":[1,2]}""", Text(CardType.SUBJECT, "List", value));

    [Fact]
    public void Image_IsOnlyTheKey_NeverTheValue() => Assert.Equal("Beach", Text(CardType.IMAGE, "Beach", "\"https://x/beach.png\""));

    [Fact]
    public void Audio_IsKeyArtistAlbum_NeverSrcOrCover() => Assert.Equal("Song · Artist · Album",
        Text(CardType.AUDIO, "Song", """{"src":"https://x/a.mp3","artist":"Artist","album":"Album","cover":"https://x/c.png"}"""));

    [Fact]
    public void Audio_SkipsMissingAndBlankTags() =>
        Assert.Equal("Song · Album", Text(CardType.AUDIO, "Song", """{"artist":"  ","album":"Album"}"""));

    [Theory]
    [InlineData(null)]
    [InlineData("\"just a string\"")]
    [InlineData("[1,2]")]
    [InlineData("""{"artist": 5}""")]
    public void Audio_MissingOrMalformedValue_IsOnlyTheKey(string? value) => Assert.Equal("Song", Text(CardType.AUDIO, "Song", value));
}
