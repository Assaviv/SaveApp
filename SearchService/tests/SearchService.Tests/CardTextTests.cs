using System.Text.Json;
using SaveApp.Contracts;
using SaveApp.Search.Embeddings;

namespace SaveApp.Search.Tests;

public class CardTextTests
{
    private static string Text(CardType type, string key, string? value) => new CardResponse
    {
        CardType = type, Key = key, Value = value is null ? null! : JsonDocument.Parse(value).RootElement
    }.ToText();

    [Theory]
    [InlineData(CardType.KEY_VALUE)]
    [InlineData(CardType.STORY)]
    [InlineData(CardType.SUBJECT)]
    [InlineData(CardType.LINK)]
    public void TextCard_IsKeyColonValue(CardType type) => Assert.Equal("Dog: Rex", Text(type, "Dog", "\"Rex\""));

    [Fact]
    public void NoValue_KeepsTheKey() => Assert.Equal("Dog: ", Text(CardType.KEY_VALUE, "Dog", null));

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
