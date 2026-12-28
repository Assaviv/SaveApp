using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CollectionsDB.Domain.Collections;
using CollectionsService.IntegrationTests.Support;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Api;

/// <summary>
/// HTTP through the real Program.cs (startup migrations, JSON enum names, X-Profile user) against the container,
/// as the gateway would call it.
/// </summary>
[Collection(PostgresCollection.Name)]
public class ApiTests(PostgresFixture fixture)
{
    private static readonly JsonSerializerOptions Json = ApiFactory.Json;

    private HttpClient Client(string userId) => fixture.Api.ClientFor(userId);

    /// <summary>No X-Profile (gateway security off, or a direct call): 401 from UseUnauthorizedAs401, not a 500.</summary>
    [Theory]
    [InlineData("GET", "api/Sync/changes?since=0")]
    [InlineData("GET", "api/Collections/00000000-0000-0000-0000-000000000000")]
    [InlineData("POST", "api/RAG/search")]
    public async Task ARequestWithoutAUser_Is401(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST") request.Content = JsonContent.Create("my dog");

        var response = await fixture.Api.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>The routes match only 36 characters: another id would be saved and then unreachable.</summary>
    [Theory]
    [InlineData(35, HttpStatusCode.BadRequest)]
    [InlineData(36, HttpStatusCode.Created)]
    [InlineData(37, HttpStatusCode.BadRequest)]
    public async Task ACollectionId_IsExactly36Characters(int length, HttpStatusCode expected)
    {
        var id = (Data.NewId() + "x")[^length..];

        var response = await Client(Data.NewUser()).PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = id, Title = "Pets", Description = "", Emoji = "🐶" }, Json);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(36, HttpStatusCode.Created)]
    [InlineData(37, HttpStatusCode.BadRequest)]
    public async Task ACardId_IsAtMost36Characters(int length, HttpStatusCode expected)
    {
        var client = Client(Data.NewUser());
        var collectionId = await CreateCollectionAsync(client);
        var id = (Data.NewId() + "x")[^length..];

        var response = await client.PostAsJsonAsync($"api/Collections/{collectionId}/Cards",
            new CardRequest { Id = id, CardType = CardType.STORY, Key = "k", Value = "v", Rank = "a0" }, Json);

        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<ChangesResponse> ChangesAsync(HttpClient client, long since) =>
        (await client.GetFromJsonAsync<ChangesResponse>($"api/Sync/changes?since={since}", Json))!;

    private static async Task<string> CreateCollectionAsync(HttpClient client, string title = "Pets")
    {
        var id = Data.NewId();
        var response = await client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = id, Title = title, Description = "", Emoji = "🐶" }, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return id;
    }

    private static CardRequest Card(string key, string value, string rank = "a0") =>
        new() { Id = Data.NewId(), Key = key, Value = value, CardType = CardType.KEY_VALUE, Rank = rank };

    private static async Task CreateCardAsync(HttpClient client, string collectionId, CardRequest card)
    {
        var response = await client.PostAsJsonAsync($"api/Collections/{collectionId}/Cards", card, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task FirstSync_IsAReset_WithTheUsersInbox()
    {
        var user = Data.NewUser();

        var changes = await ChangesAsync(Client(user), 0);

        Assert.True(changes.Reset);
        var inbox = Assert.Single(changes.Collections);
        Assert.Equal((InboxId.For(user), CollectionKind.INBOX), (inbox.Id, inbox.Kind));
        Assert.Equal(inbox.Version, changes.Version);
    }

    [Fact]
    public async Task CollectionAndCardRoundTrip_ThroughDeltaSync()
    {
        var client = Client(Data.NewUser());
        var watermark = (await ChangesAsync(client, 0)).Version;
        var collectionId = await CreateCollectionAsync(client);
        var card = Card("Dog", "Rex");

        await CreateCardAsync(client, collectionId, card);
        await CreateCardAsync(client, collectionId, card); // outbox replay: still 201, no duplicate

        var collection = (await client.GetFromJsonAsync<CollectionResponse>($"api/Collections/{collectionId}", Json))!;
        var stored = Assert.Single(collection.Cards);
        Assert.Equal((card.Id, collectionId, "a0"), (stored.Id, stored.CollectionId, stored.Rank));
        Assert.Equal("Rex", ((JsonElement)stored.Value).GetString());

        var delta = await ChangesAsync(client, watermark);
        Assert.False(delta.Reset);
        Assert.Equal([collectionId], delta.Collections.Select(c => c.Id));
        Assert.Equal([card.Id], delta.Cards.Select(c => c.Id));
        Assert.Equal(stored.Version, delta.Version);

        var delete = new HttpRequestMessage(HttpMethod.Delete, $"api/Collections/{collectionId}/Cards")
        {
            Content = JsonContent.Create(new DeleteCardRequest { CardId = card.Id! }, options: Json)
        };
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(delete)).StatusCode);

        var afterDelete = await ChangesAsync(client, delta.Version);
        var deleted = Assert.Single(afterDelete.Deleted);
        Assert.Equal((TombstoneKind.CARD, card.Id, collectionId), (deleted.Kind, deleted.Id, deleted.CollectionId));
    }

    [Fact]
    public async Task EnumsTravelAsNames()
    {
        var client = Client(Data.NewUser());
        var collectionId = await CreateCollectionAsync(client);
        await CreateCardAsync(client, collectionId, Card("Dog", "Rex"));

        var raw = await client.GetStringAsync($"api/Collections/{collectionId}");

        Assert.Contains("\"cardType\":\"KEY_VALUE\"", raw);
        Assert.Contains("\"kind\":\"NORMAL\"", raw);
    }

    [Fact]
    public async Task MoveCard_ToAnotherCollection()
    {
        var client = Client(Data.NewUser());
        var source = await CreateCollectionAsync(client);
        var target = await CreateCollectionAsync(client, "Target");
        var card = Card("Dog", "Rex");
        await CreateCardAsync(client, source, card);

        var response = await client.PostAsJsonAsync($"api/Collections/{target}/Cards/{card.Id}/move", new MoveCardRequest { Rank = "m0" }, Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<CollectionResponse>($"api/Collections/{source}", Json))!.Cards);
        var moved = Assert.Single((await client.GetFromJsonAsync<CollectionResponse>($"api/Collections/{target}", Json))!.Cards);
        Assert.Equal((card.Id, "m0"), (moved.Id, moved.Rank));
    }

    [Fact]
    public async Task AnotherUser_Gets404_AndChangesNothing()
    {
        var owner = Client(Data.NewUser());
        var collectionId = await CreateCollectionAsync(owner);
        var other = Client(Data.NewUser());

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"api/Collections/{collectionId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"api/Collections/{collectionId}",
            new UpdateCollectionRequest { Title = "Hacked", Description = "", Emoji = "💀" }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"api/Collections/{collectionId}")).StatusCode);

        Assert.Equal("Pets", (await owner.GetFromJsonAsync<CollectionResponse>($"api/Collections/{collectionId}", Json))!.Title);
    }

    [Fact]
    public async Task DeletingTheInbox_Answers204_ButKeepsIt()
    {
        var user = Data.NewUser();
        var client = Client(user);
        await ChangesAsync(client, 0);

        var response = await client.DeleteAsync($"api/Collections/{InboxId.For(user)}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"api/Collections/{InboxId.For(user)}")).StatusCode);
    }

    [Fact]
    public async Task RagSearch_StreamsTheMatchingCardsThenTheAnswer()
    {
        var client = Client(Data.NewUser());
        var collectionId = await CreateCollectionAsync(client);
        var dog = Card("Dog", "Rex");
        await CreateCardAsync(client, collectionId, dog);                 // embedded by the fake embedder on create
        await CreateCardAsync(client, collectionId, Card("Car", "Blue"));

        var response = await client.PostAsJsonAsync("api/RAG/search", "my dog Rex"); // close to "Dog: Rex", far from "Car: Blue"

        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = (await response.Content.ReadAsStringAsync())
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => block.Split('\n'))
            .Select(lines => (Event: lines[0]["event: ".Length..], Data: lines[1]["data: ".Length..]))
            .ToList();

        Assert.Equal("cards", events[0].Event);
        var cards = JsonSerializer.Deserialize<List<CardResponse>>(events[0].Data, Json)!;
        Assert.Equal([dog.Id], cards.Select(c => c.Id));
        Assert.Equal(collectionId, cards[0].CollectionId);
        Assert.Equal(string.Concat(ApiFactory.AnswerTokens),
            string.Concat(events.Where(e => e.Event == "token").Select(e => JsonSerializer.Deserialize<string>(e.Data))));
        Assert.Equal("done", events[^1].Event);
    }
}
