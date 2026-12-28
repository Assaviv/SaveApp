using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CollectionsDB.Domain.Cards;
using CollectionsService.Tests.Support;
using SaveApp.Contracts;
using SaveApp.Search.IntegrationTests.Support;

namespace SaveApp.Search.IntegrationTests;

/// <summary>POST api/RAG/search through the real Program.cs, over an index filled by real events.</summary>
[Collection(PostgresCollection.Name)]
public class RagApiTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly UserIndex _index = new(postgres);
    private readonly FakeEmbedder _embedder = new();
    private SearchApi _api = null!;

    public Task InitializeAsync()
    {
        _api = new SearchApi(postgres.SearchConnectionString, _embedder);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _api.DisposeAsync();

    private async Task<string> AddAsync(string key, string valueJson, CardType type = CardType.KEY_VALUE, UserIndex? index = null)
    {
        var card = new Card
        {
            Id = Guid.NewGuid().ToString(), CollectionId = "collection", Key = key, CardType = type, Rank = "a0",
            Value = JsonDocument.Parse(valueJson).RootElement
        };
        await (index ?? _index).ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        return card.Id;
    }

    private static async Task<List<(string Event, string Data)>> SearchAsync(HttpClient client, string question)
    {
        var response = await client.PostAsJsonAsync("api/RAG/search", question);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        return (await response.Content.ReadAsStringAsync())
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => block.Split('\n'))
            .Select(lines => (lines[0]["event: ".Length..], lines[1]["data: ".Length..]))
            .ToList();
    }

    private async Task<List<CardResponse>> FoundAsync(string question)
    {
        var events = await SearchAsync(_api.ClientFor(_index.UserId), question);
        Assert.Equal("cards", events[0].Event);
        return JsonSerializer.Deserialize<List<CardResponse>>(events[0].Data, Json)!;
    }

    [Fact]
    public async Task StreamsTheCards_ThenTheAnswer_ThenDone()
    {
        var id = await AddAsync("Dog", "\"Rex\"");

        var events = await SearchAsync(_api.ClientFor(_index.UserId), "dog rex");

        Assert.Equal(["cards", "token", "token", "done"], events.Select(e => e.Event));
        using var cards = JsonDocument.Parse(events[0].Data);
        var card = Assert.Single(cards.RootElement.EnumerateArray());
        Assert.Equal(
            (id, "collection", "KEY_VALUE", "Rex", 1L),
            (card.GetProperty("id").GetString(), card.GetProperty("collectionId").GetString(), card.GetProperty("cardType").GetString(),
                card.GetProperty("value").GetString(), card.GetProperty("version").GetInt64()));
        Assert.Equal(SearchApi.AnswerTokens, events.Where(e => e.Event == "token").Select(e => JsonSerializer.Deserialize<string>(e.Data)));
    }

    [Fact]
    public async Task ReturnsTheNearestThree_NearestFirst_WithinTheDistanceLimit()
    {
        foreach (var name in new[] { "Max", "Rex", "Bo", "Fido" }) await AddAsync("Dog", $"\"{name}\"");
        await AddAsync("Car", "\"Blue\"");

        var found = await FoundAsync("dog rex");

        Assert.Equal(3, found.Count);
        Assert.Equal("Rex", ((JsonElement)found[0].Value!).GetString());
        Assert.All(found, c => Assert.Equal("Dog", c.Key));
        Assert.Empty(await FoundAsync("boat")); // shares no word with any card: distance 1
    }

    [Fact]
    public async Task ADeletedCard_IsNotFound()
    {
        var id = await AddAsync("Dog", "\"Rex\"");
        await _index.DeleteAsync(id, 2);

        Assert.Empty(await FoundAsync("dog rex"));
    }

    [Fact]
    public async Task AnotherUsersCard_IsNotFound()
    {
        await AddAsync("Dog", "\"Rex\"", index: new UserIndex(postgres));

        Assert.Empty(await FoundAsync("dog rex"));
    }

    [Fact]
    public async Task UploadedMedia_IsLeftOut()
    {
        var image = await AddAsync("Beach", "\"data:image/webp;base64,AAAA\"", CardType.IMAGE);
        var song = await AddAsync("Beach", """{"src":"data:audio/mp3;base64,AAAA","artist":"Boys"}""", CardType.AUDIO);

        var found = (await FoundAsync("beach")).ToDictionary(c => c.Id);

        Assert.Null(found[image].Value);
        var audio = (JsonElement)found[song].Value!;
        Assert.False(audio.TryGetProperty("src", out _));
        Assert.Equal("Boys", audio.GetProperty("artist").GetString());
    }

    [Fact]
    public async Task WithoutAUser_Is401_AndNothingIsEmbedded()
    {
        var response = await _api.CreateClient().PostAsJsonAsync("api/RAG/search", "dog");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_embedder.Texts);
    }

    [Fact]
    public async Task AnEmptyQuestion_Is400() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await _api.ClientFor(_index.UserId).PostAsJsonAsync("api/RAG/search", "")).StatusCode);

    [Fact]
    public async Task OllamaFails_TheCardsStillArrive_ThenAnError()
    {
        await AddAsync("Dog", "\"Rex\"");
        await using var api = new SearchApi(postgres.SearchConnectionString, _embedder, ollama: FakeHttpHandler.Throwing(new HttpRequestException("down")));

        var events = await SearchAsync(api.ClientFor(_index.UserId), "dog rex");

        Assert.Equal(["cards", "error"], events.Select(e => e.Event));
    }
}
