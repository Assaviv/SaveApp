using System.Text.Json;
using CollectionsDB.Domain.Cards;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Domain;

public class CardTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Id_BlankFromClient_GetsAFreshGuid(string? id)
    {
        var card = new Card { Id = id! };

        Assert.True(Guid.TryParse(card.Id, out _));
    }

    [Fact]
    public void Id_GivenByClient_IsKept()
    {
        var card = new Card { Id = "client-id" };

        Assert.Equal("client-id", card.Id);
    }

    [Theory]
    [InlineData(CardType.KEY_VALUE)]
    [InlineData(CardType.STORY)]
    [InlineData(CardType.SUBJECT)]
    [InlineData(CardType.LINK)]
    public void ToText_TextCard_IsKeyColonValue(CardType type)
    {
        var card = new Card { Key = "Dog", Value = Json("\"Rex\""), CardType = type };

        Assert.Equal("Dog: Rex", card.ToText());
    }

    [Fact]
    public void ToText_NoValue_KeepsTheKey()
    {
        var card = new Card { Key = "Dog", Value = null, CardType = CardType.KEY_VALUE };

        Assert.Equal("Dog: ", card.ToText());
    }

    [Fact]
    public void ToText_Image_IsOnlyTheKey_NeverTheBase64()
    {
        var card = new Card { Key = "Beach", Value = Json("\"data:image/webp;base64,AAAA\""), CardType = CardType.IMAGE };

        Assert.Equal("Beach", card.ToText());
    }

    [Fact]
    public void ToText_Audio_IsKeyArtistAlbum_NeverSrcOrCover()
    {
        var card = new Card
        {
            Key = "Song",
            Value = Json("""{"src":"data:audio/mp3;base64,AAAA","artist":"Artist","album":"Album","cover":"data:image/png;base64,BBBB"}"""),
            CardType = CardType.AUDIO
        };

        var text = card.ToText();

        Assert.Equal("Song · Artist · Album", text);
        Assert.DoesNotContain("base64", text);
    }

    [Fact]
    public void ToText_Audio_SkipsMissingAndBlankTags()
    {
        var card = new Card
        {
            Key = "Song",
            Value = Json("""{"src":"x","artist":"  ","album":"Album"}"""),
            CardType = CardType.AUDIO
        };

        Assert.Equal("Song · Album", card.ToText());
    }

    [Theory]
    [InlineData("\"just a string\"")]
    [InlineData("[1,2]")]
    [InlineData("""{"artist": 5}""")]
    public void ToText_Audio_MalformedValue_IsOnlyTheKey(string value)
    {
        var card = new Card { Key = "Song", Value = Json(value), CardType = CardType.AUDIO };

        Assert.Equal("Song", card.ToText());
    }

    [Fact]
    public void ToText_Audio_NoValue_IsOnlyTheKey()
    {
        var card = new Card { Key = "Song", Value = null, CardType = CardType.AUDIO };

        Assert.Equal("Song", card.ToText());
    }
}
