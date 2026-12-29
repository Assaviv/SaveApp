using System.Text.Json;
using CollectionsDB.Domain.Cards;
using Microsoft.EntityFrameworkCore;
using SaveApp.Contracts;
using SaveApp.Search.IntegrationTests.Support;

namespace SaveApp.Search.IntegrationTests;

/// <summary>Events applied to <c>search.card_embeddings</c>, by the consumer rules in contracts/schemas/events.yaml.</summary>
[Collection(PostgresCollection.Name)]
public class CardEmbedderTests(PostgresFixture postgres)
{
    private readonly UserEvents _events = new(postgres);

    /// <summary>A card stored by CollectionsService: a vector can't exist without one.</summary>
    private async Task<string> StoredCardAsync() =>
        (await postgres.AddCardAsync(_events.UserId, CardType.KEY_VALUE, "Dog", "\"stored\"")).Id;

    /// <summary>The card as an event carries it.</summary>
    private static Card Card(string id, string value) => new()
    {
        Id = id, CollectionId = "collection", Key = "Dog", Rank = "a0", CardType = CardType.KEY_VALUE,
        Value = JsonSerializer.SerializeToElement(value)
    };

    private static float[] VectorOf(string text) => FakeEmbedder.Embed(text);

    [Fact]
    public async Task Create_StoresTheVector_AndTheVersion()
    {
        var id = await StoredCardAsync();
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, Card(id, "רקס the dog"), 5);

        var row = (await _events.FindAsync(id))!;
        Assert.Equal(5, row.Version);
        Assert.Equal(VectorOf("Dog: רקס the dog"), row.Embedding.ToArray());
        Assert.Equal(["search_document: Dog: רקס the dog"], _events.Embedder.Texts);
    }

    [Fact]
    public async Task Update_ReplacesTheVector()
    {
        var id = await StoredCardAsync();
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, Card(id, "Rex"), 1);
        await _events.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card(id, "Luna"), 2);

        var row = (await _events.FindAsync(id))!;
        Assert.Equal(2, row.Version);
        Assert.Equal(VectorOf("Dog: Luna"), row.Embedding.ToArray());
    }

    [Theory]
    [InlineData("\"Rex\"")]
    [InlineData("""{"a":"x","b":[1,2]}""")] // jsonb adds spaces
    public async Task Move_KeepsTheVector_WithoutCallingTheEmbedder(string value)
    {
        var card = Card(await StoredCardAsync(), "");
        card.Value = JsonDocument.Parse(value).RootElement;
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        var before = (await _events.FindAsync(card.Id))!;

        // As CollectionsService reads it back from its own jsonb column.
        card.Value = JsonDocument.Parse((await postgres.ScalarAsync<string>("SELECT $1::jsonb::text", value))!).RootElement;
        card.CollectionId = "other";
        card.Rank = "b1";
        await _events.ApplyAsync(CollectionsEventType.CARD_MOVED, card, 2);

        var row = (await _events.FindAsync(card.Id))!;
        Assert.Equal(2, row.Version);
        Assert.Equal(before.Embedding.ToArray(), row.Embedding.ToArray());
        Assert.Single(_events.Embedder.Texts);
    }

    [Fact]
    public async Task DeletingTheCard_DeletesItsVector_AndALateEventDoesNotBringItBack()
    {
        var id = await StoredCardAsync();
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, Card(id, "Rex"), 1);

        await postgres.DeleteCardAsync(_events.UserId, id);
        Assert.Null(await _events.FindAsync(id));

        await _events.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card(id, "Luna"), 2);
        Assert.Null(await _events.FindAsync(id));
    }

    [Fact]
    public async Task DeletingTheCollection_DeletesItsCardsVectors()
    {
        var card = await postgres.AddCardAsync(_events.UserId, CardType.KEY_VALUE, "Dog", "\"Rex\"");
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);

        await using (var db = postgres.CreateCollectionsContext(_events.UserId))
            await db.Collections.Where(c => c.Id == card.CollectionId).ExecuteDeleteAsync();

        Assert.Null(await _events.FindAsync(card.Id));
    }

    [Fact]
    public async Task ACardDeletedWhileItIsEmbedding_StoresNothing()
    {
        var id = await StoredCardAsync();
        _events.Embedder.BeforeAnswer = () => postgres.DeleteCardAsync(_events.UserId, id);

        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, Card(id, "Rex"), 1);

        Assert.Null(await _events.FindAsync(id));
    }

    [Fact]
    public async Task TheSameEventTwice_ChangesNothing()
    {
        var card = Card(await StoredCardAsync(), "Rex");
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);

        Assert.Equal(VectorOf("Dog: Rex"), (await _events.FindAsync(card.Id))!.Embedding.ToArray());
        Assert.Single(_events.Embedder.Texts);
    }

    [Fact]
    public async Task AnOlderEvent_AfterANewerOne_IsIgnored()
    {
        var id = await StoredCardAsync();
        await _events.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card(id, "new"), 3);
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, Card(id, "old"), 1);

        var row = (await _events.FindAsync(id))!;
        Assert.Equal(3, row.Version);
        Assert.Equal(VectorOf("Dog: new"), row.Embedding.ToArray());
    }

    // Two events at once: the older one has already passed its version check and waits for the embedder while the newer
    // one is stored. Only the guard in the SQL can stop it.
    [Fact]
    public async Task ANewerEvent_StoredWhileAnOlderOneIsEmbedding_Wins()
    {
        var id = await StoredCardAsync();
        var embedding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _events.Embedder.BeforeAnswer = () => { embedding.SetResult(); return release.Task; };
        var older = _events.ApplyAsync(CollectionsEventType.CARD_CREATED, Card(id, "old"), 1);
        await embedding.Task;
        _events.Embedder.BeforeAnswer = () => Task.CompletedTask;

        await _events.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card(id, "new"), 2);
        release.SetResult();
        await older;

        var row = (await _events.FindAsync(id))!;
        Assert.Equal(2, row.Version);
        Assert.Equal(VectorOf("Dog: new"), row.Embedding.ToArray());
    }

    [Fact]
    public async Task EmbedderDown_Throws_KeepsTheStoredRow_AndARetrySucceeds()
    {
        var id = await StoredCardAsync();
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, Card(id, "old"), 1);
        _events.Embedder.BeforeAnswer = () => throw new HttpRequestException("down");

        await Assert.ThrowsAsync<HttpRequestException>(() => _events.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card(id, "new"), 2));
        var row = (await _events.FindAsync(id))!;
        Assert.Equal(1, row.Version);
        Assert.Equal(VectorOf("Dog: old"), row.Embedding.ToArray());

        _events.Embedder.BeforeAnswer = () => Task.CompletedTask;
        await _events.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card(id, "new"), 2);
        row = (await _events.FindAsync(id))!;
        Assert.Equal(2, row.Version);
        Assert.Equal(VectorOf("Dog: new"), row.Embedding.ToArray());
    }

    [Fact]
    public async Task AnotherUser_DoesNotSeeTheVector()
    {
        var id = await StoredCardAsync();
        await _events.ApplyAsync(CollectionsEventType.CARD_CREATED, Card(id, "Rex"), 1);

        Assert.Null(await new UserEvents(postgres).FindAsync(id));
    }
}
