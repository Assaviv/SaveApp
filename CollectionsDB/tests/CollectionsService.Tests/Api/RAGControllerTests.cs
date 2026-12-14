using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CollectionsDB.Application.Rag;
using CollectionsDB.Controllers;
using CollectionsDB.Domain.Cards;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Api;

public class RAGControllerTests
{
    private readonly IRagService _rag = Substitute.For<IRagService>();
    private readonly DefaultHttpContext _http = new();

    public RAGControllerTests() => _http.Response.Body = new MemoryStream();

    private RAGController Controller => new(_rag) { ControllerContext = new ControllerContext { HttpContext = _http } };

    private string Body => Encoding.UTF8.GetString(((MemoryStream)_http.Response.Body).ToArray());

    /// <summary>The (event, data) pairs written to the SSE stream, in order.</summary>
    private List<(string Event, string Data)> Events() =>
        Body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => block.Split('\n'))
            .Select(lines => (lines[0]["event: ".Length..], lines[1]["data: ".Length..]))
            .ToList();

    private static async IAsyncEnumerable<string> Tokens(
        IEnumerable<string> tokens, Exception? fail = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var token in tokens)
        {
            await Task.Yield();
            yield return token;
        }
        if (fail is not null) throw fail;
    }

    private static Card Card(string id, string key, string valueJson, CardType type) =>
        new() { Id = id, CollectionId = "col-1", Key = key, Value = JsonDocument.Parse(valueJson).RootElement, CardType = type };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task BlankQuery_Is400_AndSearchesNothing(string? query)
    {
        await Controller.Search(query);

        Assert.Equal(400, _http.Response.StatusCode);
        await _rag.DidNotReceive().SearchCardsAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task StreamsCardsThenTokensThenDone()
    {
        var cards = new List<Card> { Card("k1", "Dog", "\"Rex\"", CardType.KEY_VALUE) };
        _rag.SearchCardsAsync("dog?").Returns(cards);
        _rag.StreamAnswerAsync("dog?", cards, Arg.Any<CancellationToken>()).Returns(Tokens(["Rex ", "[1]"]));

        await Controller.Search("dog?");

        Assert.Equal(200, _http.Response.StatusCode);
        Assert.Equal("text/event-stream", _http.Response.ContentType);
        var events = Events();
        Assert.Equal(["cards", "token", "token", "done"], events.Select(e => e.Event));
        Assert.Equal("\"Rex \"", events[1].Data);
        Assert.Equal("\"[1]\"", events[2].Data);
    }

    [Fact]
    public async Task CardsEvent_CarriesTheRealCollectionAndTypeByName()
    {
        var cards = new List<Card> { Card("k1", "Dog", "\"Rex\"", CardType.KEY_VALUE) };
        _rag.SearchCardsAsync("q").Returns(cards);
        _rag.StreamAnswerAsync("q", cards, Arg.Any<CancellationToken>()).Returns(Tokens([]));

        await Controller.Search("q");

        using var json = JsonDocument.Parse(Events()[0].Data);
        var card = json.RootElement.EnumerateArray().Single();
        Assert.Equal("k1", card.GetProperty("id").GetString());
        Assert.Equal("col-1", card.GetProperty("collectionId").GetString());
        Assert.Equal("KEY_VALUE", card.GetProperty("cardType").GetString());
        Assert.Equal("Rex", card.GetProperty("value").GetString());
    }

    [Fact]
    public async Task CardsEvent_DropsAudioSrc_KeepsTheTags()
    {
        var cards = new List<Card>
        {
            Card("k1", "Song", """{"src":"data:audio/mp3;base64,AAAA","artist":"A","cover":"data:image/png;base64,C"}""", CardType.AUDIO)
        };
        _rag.SearchCardsAsync("q").Returns(cards);
        _rag.StreamAnswerAsync("q", cards, Arg.Any<CancellationToken>()).Returns(Tokens([]));

        await Controller.Search("q");

        using var json = JsonDocument.Parse(Events()[0].Data);
        var value = json.RootElement[0].GetProperty("value");
        Assert.False(value.TryGetProperty("src", out _));
        Assert.Equal("A", value.GetProperty("artist").GetString());
        Assert.True(value.TryGetProperty("cover", out _));
    }

    [Fact]
    public async Task GenerationFails_SendsAnErrorEvent()
    {
        _rag.SearchCardsAsync("q").Returns(new List<Card>());
        _rag.StreamAnswerAsync("q", Arg.Any<IReadOnlyList<Card>>(), Arg.Any<CancellationToken>())
            .Returns(Tokens(["partial"], new HttpRequestException("ollama down")));

        await Controller.Search("q");

        var events = Events();
        Assert.Equal(["cards", "token", "error"], events.Select(e => e.Event));
        Assert.Equal("\"Answer generation failed.\"", events[2].Data);
    }

    [Fact]
    public async Task ClientAborts_StopsQuietly_WithoutAnErrorEvent()
    {
        using var aborted = new CancellationTokenSource();
        _http.RequestAborted = aborted.Token;
        _rag.SearchCardsAsync("q").Returns(new List<Card>());
        _rag.StreamAnswerAsync("q", Arg.Any<IReadOnlyList<Card>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                aborted.Cancel();
                return Tokens([], new OperationCanceledException(aborted.Token));
            });

        await Controller.Search("q");

        Assert.Equal(["cards"], Events().Select(e => e.Event));
    }
}
