using System.Net;
using System.Net.Http.Json;
using CollectionsService.IntegrationTests.Support;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Api;

/// <summary>
/// createdAt keeps the client's time unless it is missing or in the future; updatedAt is stamped by the
/// version trigger on every write, moves included.
/// </summary>
[Collection(PostgresCollection.Name)]
public class TimestampTests(PostgresFixture fixture)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = ApiFactory.Json;
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30); // host vs container clock
    private static readonly DateTimeOffset Past = new(2024, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private HttpClient Client() => fixture.Api.ClientFor(Data.NewUser());

    private static async Task<string> CreateCollectionAsync(HttpClient client, DateTimeOffset? createdAt = null)
    {
        var id = Data.NewId();
        var response = await client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = id, Title = "Pets", Description = "", Emoji = "🐶", CreatedAt = createdAt }, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return id;
    }

    private static async Task<CardResponse> CreateCardAsync(HttpClient client, string collectionId, DateTimeOffset? createdAt)
    {
        var card = new CardRequest
        {
            Id = Data.NewId(), Key = "Dog", Value = "Rex", CardType = CardType.KEY_VALUE, Rank = "a0", CreatedAt = createdAt,
        };
        var response = await client.PostAsJsonAsync($"api/Collections/{collectionId}/Cards", card, Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await GetCardAsync(client, collectionId, card.Id!);
    }

    private static async Task<CollectionResponse> GetCollectionAsync(HttpClient client, string id) =>
        (await client.GetFromJsonAsync<CollectionResponse>($"api/Collections/{id}", Json))!;

    private static async Task<CardResponse> GetCardAsync(HttpClient client, string collectionId, string cardId) =>
        (await GetCollectionAsync(client, collectionId)).Cards.Single(c => c.Id == cardId);

    private static void AssertNow(DateTimeOffset? value) =>
        Assert.InRange(value!.Value, DateTimeOffset.UtcNow - Skew, DateTimeOffset.UtcNow + Skew);

    [Fact]
    public async Task CardCreatedAt_IsServerTime_WhenMissingOrInTheFuture()
    {
        var client = Client();
        var collectionId = await CreateCollectionAsync(client);

        AssertNow((await CreateCardAsync(client, collectionId, null)).CreatedAt);
        AssertNow((await CreateCardAsync(client, collectionId, DateTimeOffset.UtcNow.AddDays(30))).CreatedAt);
    }

    [Fact]
    public async Task CardCreatedAt_KeepsAPastClientTime_InAnyOffset()
    {
        var client = Client();
        var collectionId = await CreateCollectionAsync(client);

        var card = await CreateCardAsync(client, collectionId, Past.ToOffset(TimeSpan.FromHours(2)));

        Assert.Equal(Past, card.CreatedAt);
        AssertNow(card.UpdatedAt);
    }

    [Fact]
    public async Task UpdateAndMove_ChangeUpdatedAt_NeverCreatedAt()
    {
        var client = Client();
        var source = await CreateCollectionAsync(client);
        var target = await CreateCollectionAsync(client);
        var created = await CreateCardAsync(client, source, Past);

        var put = await client.PutAsJsonAsync($"api/Collections/{source}/Cards",
            new CardRequest { Id = created.Id, Key = "Dog", Value = "Max", CardType = CardType.KEY_VALUE, CreatedAt = DateTimeOffset.UtcNow }, Json);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var updated = await GetCardAsync(client, source, created.Id);
        Assert.Equal(Past, updated.CreatedAt);
        Assert.True(updated.UpdatedAt > created.UpdatedAt);

        var move = await client.PostAsJsonAsync($"api/Collections/{target}/Cards/{created.Id}/move", new MoveCardRequest { Rank = "m0" }, Json);
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        var moved = await GetCardAsync(client, target, created.Id);
        Assert.Equal(Past, moved.CreatedAt);
        Assert.True(moved.UpdatedAt > updated.UpdatedAt);
    }

    [Fact]
    public async Task CollectionTimestamps_ReachSync_AndUpdateBumpsUpdatedAt()
    {
        var client = Client();
        var id = await CreateCollectionAsync(client, Past);
        var created = await GetCollectionAsync(client, id);
        Assert.Equal(Past, created.CreatedAt);

        var put = await client.PutAsJsonAsync($"api/Collections/{id}",
            new UpdateCollectionRequest { Title = "Dogs", Description = "", Emoji = "🐶" }, Json);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);

        var reset = (await client.GetFromJsonAsync<ChangesResponse>("api/Sync/changes?since=0", Json))!;
        var synced = reset.Collections.Single(c => c.Id == id);
        Assert.Equal(Past, synced.CreatedAt);
        Assert.True(synced.UpdatedAt > created.UpdatedAt);
        AssertNow(reset.Collections.Single(c => c.Kind == CollectionKind.INBOX).CreatedAt);
    }
}
