using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsService.IntegrationTests.Support;
using SaveApp.Contracts;
using SaveApp.Search.IntegrationTests.Support;
using PostgresCollection = SaveApp.Search.IntegrationTests.Support.PostgresCollection;
using PostgresFixture = SaveApp.Search.IntegrationTests.Support.PostgresFixture;

namespace SaveApp.Search.IntegrationTests;

/// <summary>Events applied to <c>search.cards</c>, by the consumer rules in contracts/schemas/events.yaml.</summary>
[Collection(PostgresCollection.Name)]
public class CardIndexTests(PostgresFixture postgres)
{
    private readonly UserIndex _index = new(postgres);

    private static Card Card(string value, string? id = null, string collectionId = "collection", string rank = "a0") => new()
    {
        Id = id ?? Guid.NewGuid().ToString(), CollectionId = collectionId, Key = "Dog", Rank = rank, CardType = CardType.KEY_VALUE,
        Value = JsonSerializer.SerializeToElement(value)
    };

    private static float[] VectorOf(string text) => FakeEmbeddingHandler.Embed(text);

    [Fact]
    public async Task Create_StoresTheCard_ItsVector_AndItsVersion()
    {
        var card = Card("רקס the dog");
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 5);

        var row = (await _index.FindAsync(card.Id))!;
        Assert.Equal(5, row.Version);
        Assert.Equal("רקס the dog", row.Card!.Value.ToString());
        Assert.Equal("collection", row.Card.CollectionId);
        Assert.Equal(CardType.KEY_VALUE, row.Card.CardType);
        Assert.Equal(VectorOf("Dog: רקס the dog"), row.Embedding!.ToArray());
        Assert.Null(row.DeletedAt);
        Assert.Equal(["search_document: Dog: רקס the dog"], _index.Embedder.Texts);
    }

    [Fact]
    public async Task Update_ReplacesTheCard_AndItsVector()
    {
        var id = Guid.NewGuid().ToString();
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, Card("Rex", id), 1);
        await _index.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card("Luna", id), 2);

        var row = (await _index.FindAsync(id))!;
        Assert.Equal(2, row.Version);
        Assert.Equal("Luna", row.Card!.Value.ToString());
        Assert.Equal(VectorOf("Dog: Luna"), row.Embedding!.ToArray());
    }

    [Theory]
    [InlineData("\"Rex\"")]
    [InlineData("""{"b":[1,2],"a":"x"}""")] // jsonb reformats an object
    public async Task Move_KeepsTheVector_WithoutCallingTheEmbedder(string value)
    {
        var card = Card("");
        // As CollectionsService reads it back from its own jsonb column.
        card.Value = JsonDocument.Parse((await postgres.ScalarAsync<string>("SELECT $1::jsonb::text", value))!).RootElement;
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        var before = (await _index.FindAsync(card.Id))!;

        card.CollectionId = "other";
        card.Rank = "b1";
        await _index.ApplyAsync(CollectionsEventType.CARD_MOVED, card, 2);

        var row = (await _index.FindAsync(card.Id))!;
        Assert.Equal((2, "other", "b1"), (row.Version, row.Card!.CollectionId, row.Card.Rank));
        Assert.Equal(before.Embedding!.ToArray(), row.Embedding!.ToArray());
        Assert.Single(_index.Embedder.Texts);
    }

    [Fact]
    public async Task Delete_LeavesATombstone_EvenWithTheEmbedderDown()
    {
        var card = Card("Rex");
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        _index.Embedder.BeforeAnswer = () => throw new HttpRequestException("down");

        await _index.DeleteAsync(card.Id, 2);

        var row = (await _index.FindAsync(card.Id))!;
        Assert.Equal(2, row.Version);
        Assert.Null(row.Card);
        Assert.Null(row.Embedding);
        Assert.NotNull(row.DeletedAt);
    }

    [Fact]
    public async Task TheSameEventTwice_ChangesNothing()
    {
        var card = Card("Rex");
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        Assert.Equal("Rex", (await _index.FindAsync(card.Id))!.Card!.Value.ToString());
        Assert.Single(_index.Embedder.Texts);

        await _index.DeleteAsync(card.Id, 2);
        var deletedAt = (await _index.FindAsync(card.Id))!.DeletedAt;
        await _index.DeleteAsync(card.Id, 2);
        Assert.Equal(deletedAt, (await _index.FindAsync(card.Id))!.DeletedAt);
    }

    [Fact]
    public async Task AnOlderEvent_AfterANewerOne_IsIgnored()
    {
        var id = Guid.NewGuid().ToString();
        await _index.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card("new", id), 3);
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, Card("old", id), 1);
        await _index.DeleteAsync(id, 2);

        var row = (await _index.FindAsync(id))!;
        Assert.Equal((3, "new"), (row.Version, row.Card!.Value.ToString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the delete can even arrive before any other event of the card
    public async Task ALateUpdate_AfterADelete_DoesNotBringTheCardBack(bool known)
    {
        var card = Card("Rex");
        if (known) await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        await _index.DeleteAsync(card.Id, 3);
        await _index.ApplyAsync(CollectionsEventType.CARD_UPDATED, card, 2);

        var row = (await _index.FindAsync(card.Id))!;
        Assert.Equal(3, row.Version);
        Assert.Null(row.Card);
    }

    // Two events at once: the older one has already passed its version check and waits for the embedder while the newer
    // one is stored. Only the guard in the SQL can stop it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewerEvent_StoredWhileAnOlderOneIsEmbedding_Wins(bool newerIsDelete)
    {
        var id = Guid.NewGuid().ToString();
        var embedding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _index.Embedder.BeforeAnswer = () => { embedding.SetResult(); return release.Task; };
        var older = _index.ApplyAsync(CollectionsEventType.CARD_CREATED, Card("old", id), 1);
        await embedding.Task;
        _index.Embedder.BeforeAnswer = () => Task.CompletedTask;

        if (newerIsDelete) await _index.DeleteAsync(id, 2);
        else await _index.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card("new", id), 2);
        release.SetResult();
        await older;

        var row = (await _index.FindAsync(id))!;
        Assert.Equal(2, row.Version);
        Assert.Equal(newerIsDelete ? null : "new", row.Card?.Value.ToString());
        if (!newerIsDelete) Assert.Equal(VectorOf("Dog: new"), row.Embedding!.ToArray());
    }

    [Fact]
    public async Task EmbedderDown_Throws_KeepsTheStoredRow_AndARetrySucceeds()
    {
        var id = Guid.NewGuid().ToString();
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, Card("old", id), 1);
        _index.Embedder.BeforeAnswer = () => throw new HttpRequestException("down");

        await Assert.ThrowsAsync<HttpRequestException>(() => _index.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card("new", id), 2));
        var row = (await _index.FindAsync(id))!;
        Assert.Equal((1, "old"), (row.Version, row.Card!.Value.ToString()));
        Assert.Equal(VectorOf("Dog: old"), row.Embedding!.ToArray());

        _index.Embedder.BeforeAnswer = () => Task.CompletedTask;
        await _index.ApplyAsync(CollectionsEventType.CARD_UPDATED, Card("new", id), 2);
        row = (await _index.FindAsync(id))!;
        Assert.Equal((2, "new"), (row.Version, row.Card!.Value.ToString()));
        Assert.Equal(VectorOf("Dog: new"), row.Embedding!.ToArray());
    }

    [Fact]
    public async Task TwoUsers_WithTheSameCardId_DoNotAffectEachOther()
    {
        var other = new UserIndex(postgres);
        var id = Guid.NewGuid().ToString();
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, Card("mine", id), 1);
        await other.ApplyAsync(CollectionsEventType.CARD_CREATED, Card("theirs", id), 9);
        await other.DeleteAsync(id, 10);

        var row = (await _index.FindAsync(id))!;
        Assert.Equal((1, "mine"), (row.Version, row.Card!.Value.ToString()));
        Assert.Null((await other.FindAsync(id))!.Card);
    }

    [Fact]
    public async Task Purge_DeletesOnlyTombstonesOlderThanTheLimit()
    {
        var (card, recent, old) = (Card("Rex"), Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        await _index.ApplyAsync(CollectionsEventType.CARD_CREATED, card, 1);
        await _index.DeleteAsync(recent, 2);
        await _index.DeleteAsync(old, 3);
        Task Age(string id, int days) => postgres.ScalarAsync<object>(
            "UPDATE search.cards SET deleted_at = now() - make_interval(days => $2) WHERE card_id = $1", id, days);
        await Age(recent, 89);
        await Age(old, 91);

        // No user set, as in the background job.
        await using var db = postgres.CreateContext(PostgresFixture.CreateUser());
        await db.PurgeTombstonesAsync(90, CancellationToken.None);

        Assert.NotNull(await _index.FindAsync(card.Id));
        Assert.NotNull(await _index.FindAsync(recent));
        Assert.Null(await _index.FindAsync(old));
    }
}
