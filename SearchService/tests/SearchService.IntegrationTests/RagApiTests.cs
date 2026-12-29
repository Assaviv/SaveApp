using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using CollectionsService.Tests.Support;
using SaveApp.Contracts;
using SaveApp.Search.IntegrationTests.Support;

namespace SaveApp.Search.IntegrationTests;

/// <summary>POST api/RAG/search through the real Program.cs, over vectors made from real events.</summary>
[Collection(PostgresCollection.Name)]
public class RagApiTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly UserEmbeddings _embeddings = new(postgres);
    private readonly FakeEmbeddingHandler _embedder = new();
    private SearchApi _api = null!;

    public Task InitializeAsync()
    {
        _api = new SearchApi(postgres.SearchConnectionString, _embedder);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _api.DisposeAsync();

    private async Task<string> AddAsync(string key, string valueJson, CardType type = CardType.KEY_VALUE, UserEmbeddings? owner = null)
    {
        owner ??= _embeddings;
        var card = await postgres.AddCardAsync(owner.UserId, type, key, valueJson);
        await owner.ApplyAsync(CollectionsEventType.CARD_CREATED, card, card.Version);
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
        var events = await SearchAsync(_api.ClientFor(_embeddings.UserId), question);
        Assert.Equal("cards", events[0].Event);
        return JsonSerializer.Deserialize<List<CardResponse>>(events[0].Data, Json)!;
    }

    [Fact]
    public async Task StreamsTheCards_ThenTheAnswer_ThenDone()
    {
        var id = await AddAsync("Dog", "\"Rex\"");

        var events = await SearchAsync(_api.ClientFor(_embeddings.UserId), "dog rex");

        Assert.Equal(["cards", "token", "token", "done"], events.Select(e => e.Event));
        using var cards = JsonDocument.Parse(events[0].Data);
        var card = Assert.Single(cards.RootElement.EnumerateArray());
        Assert.Equal(
            (id, "KEY_VALUE", "Rex", "a0"),
            (card.GetProperty("id").GetString(), card.GetProperty("cardType").GetString(),
                card.GetProperty("value").GetString(), card.GetProperty("rank").GetString()));
        Assert.Equal(36, card.GetProperty("collectionId").GetString()!.Length);
        Assert.True(card.GetProperty("version").GetInt64() > 0);
        Assert.NotEqual(default, card.GetProperty("createdAt").GetDateTimeOffset());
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
        await _embeddings.DeleteAsync(id, 1000);

        Assert.Empty(await FoundAsync("dog rex"));
    }

    // The vectors trail CollectionsService by an event, but the cards are read as they are now.
    [Fact]
    public async Task BeforeTheEventArrives_AnEditShowsItsNewText_AndADeletedCardIsGone()
    {
        var edited = await AddAsync("Dog", "\"Rex\"");
        var deleted = await AddAsync("Dog", "\"Rex\"");
        await using (var db = postgres.CreateCollectionsContext(_embeddings.UserId))
        {
            (await db.Cards.SingleAsync(c => c.Id == edited)).Value = JsonSerializer.SerializeToElement("Luna");
            db.Cards.Remove(await db.Cards.SingleAsync(c => c.Id == deleted));
            await db.SaveChangesAsync();
        }

        var card = Assert.Single(await FoundAsync("dog rex"));

        Assert.Equal((edited, "Luna"), (card.Id, card.Value.ToString()));
    }

    [Fact]
    public async Task AnotherUsersCard_IsNotFound()
    {
        await AddAsync("Dog", "\"Rex\"", owner: new UserEmbeddings(postgres));

        Assert.Empty(await FoundAsync("dog rex"));
    }

    [Fact]
    public async Task UploadedMedia_IsLeftOut_AndLinksStay()
    {
        var image = await AddAsync("Beach", "\"data:image/webp;base64,AAAA\"", CardType.IMAGE);
        var song = await AddAsync("Beach", """{"src":"data:audio/mp3;base64,AAAA","artist":"Boys","album":"Surf"}""", CardType.AUDIO);

        var link = await AddAsync("Beach", "\"https://example.com/a.webp\"", CardType.IMAGE);

        var found = (await FoundAsync("beach")).ToDictionary(c => c.Id);

        Assert.Null(found[image].Value);
        Assert.Equal("https://example.com/a.webp", found[link].Value.ToString());
        var audio = (JsonElement)found[song].Value!;
        Assert.False(audio.TryGetProperty("src", out _));
        Assert.Equal("Boys", audio.GetProperty("artist").GetString());
        Assert.Equal("Surf", audio.GetProperty("album").GetString());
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
        Assert.Equal(HttpStatusCode.BadRequest, (await _api.ClientFor(_embeddings.UserId).PostAsJsonAsync("api/RAG/search", "")).StatusCode);

    [Fact]
    public async Task OllamaFails_TheCardsStillArrive_ThenAnError()
    {
        await AddAsync("Dog", "\"Rex\"");
        await using var api = new SearchApi(postgres.SearchConnectionString, _embedder, ollama: FakeHttpHandler.Throwing(new HttpRequestException("down")));

        var events = await SearchAsync(api.ClientFor(_embeddings.UserId), "dog rex");

        Assert.Equal(["cards", "error"], events.Select(e => e.Event));
    }
}
