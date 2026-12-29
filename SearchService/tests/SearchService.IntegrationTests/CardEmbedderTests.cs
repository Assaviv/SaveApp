using System.Text.Json;
using CollectionsDB.Domain.Cards;
using SaveApp.Contracts;
using SaveApp.Search.IntegrationTests.Support;

namespace SaveApp.Search.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class CardEmbedderTests(PostgresFixture postgres)
{
    private readonly UserEmbeddings _embeddings = new(postgres);

    private static Card NewCard(string id, string value) => new()
    {
        Id = id, CollectionId = "collection", Key = "Dog", CardType = CardType.KEY_VALUE, Rank = "a0",
        Value = JsonSerializer.SerializeToElement(value)
    };

    private static string NewId() => Guid.NewGuid().ToString();

    private async Task AssertHasAsync(string id, long version, string text)
    {
        var row = (await _embeddings.FindAsync(id))!;
        Assert.Equal((version, null), (row.Version, row.DeletedAt));
        Assert.Equal(FakeEmbeddingHandler.Embed(text), row.Embedding!.ToArray());
        Assert.NotNull(row.TextHash);
    }

    private async Task AssertDeletedAsync(string id, long version)
    {
        var row = (await _embeddings.FindAsync(id))!;
        Assert.Equal((version, null, null), (row.Version, row.Embedding, row.TextHash));
        Assert.NotNull(row.DeletedAt);
    }

    [Fact]
    public async Task CreateUpdateMoveDelete_GiveTheExpectedRow()
    {
        var id = NewId();
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_CREATED, NewCard(id, "Rex"), 1);
        await AssertHasAsync(id, 1, "Dog: Rex");

        await _embeddings.ApplyAsync(CollectionsEventType.CARD_UPDATED, NewCard(id, "Luna"), 2);
        await AssertHasAsync(id, 2, "Dog: Luna");

        await _embeddings.ApplyAsync(CollectionsEventType.CARD_MOVED, NewCard(id, "Luna"), 3);
        await AssertHasAsync(id, 3, "Dog: Luna");

        await _embeddings.DeleteAsync(id, 4);
        await AssertDeletedAsync(id, 4);
    }

    [Fact]
    public async Task OlderAndRepeatedEvents_AreIgnored()
    {
        var deleted = NewId(); // never seen before its delete
        await _embeddings.DeleteAsync(deleted, 3);
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_UPDATED, NewCard(deleted, "Rex"), 2);
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_CREATED, NewCard(deleted, "Rex"), 1);
        await AssertDeletedAsync(deleted, 3);

        var updated = NewId();
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_UPDATED, NewCard(updated, "Luna"), 2);
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_CREATED, NewCard(updated, "Rex"), 1);
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_UPDATED, NewCard(updated, "Luna"), 2);
        await _embeddings.DeleteAsync(updated, 1);
        await AssertHasAsync(updated, 2, "Dog: Luna");
        Assert.Single(_embeddings.Embedder.Texts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOlderEventStillEmbedding_DoesNotOverwriteANewerOne(bool newerIsDelete)
    {
        var id = NewId();
        var embedding = new TaskCompletionSource();
        var answer = new TaskCompletionSource();
        _embeddings.Embedder.BeforeAnswer = text =>
        {
            if (!text.EndsWith("Rex")) return Task.CompletedTask;
            embedding.SetResult();
            return answer.Task;
        };

        var older = _embeddings.ApplyAsync(CollectionsEventType.CARD_CREATED, NewCard(id, "Rex"), 1);
        await embedding.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (newerIsDelete) await _embeddings.DeleteAsync(id, 2);
        else await _embeddings.ApplyAsync(CollectionsEventType.CARD_UPDATED, NewCard(id, "Luna"), 2);
        answer.SetResult();
        await older;

        if (newerIsDelete) await AssertDeletedAsync(id, 2);
        else await AssertHasAsync(id, 2, "Dog: Luna");
    }

    [Fact]
    public async Task UnchangedText_IsNotEmbeddedAgain()
    {
        var id = NewId();
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_CREATED, NewCard(id, "Rex"), 1);
        var favorite = NewCard(id, "Rex");
        favorite.IsFavorite = true;
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_UPDATED, favorite, 2);

        Assert.Single(_embeddings.Embedder.Texts);
        await AssertHasAsync(id, 2, "Dog: Rex");
    }

    [Fact]
    public async Task ADelete_PrunesOnlyThisUsersRowsDeletedOver14DaysAgo()
    {
        var other = new UserEmbeddings(postgres);
        var (old, recent, live, others, last) = (NewId(), NewId(), NewId(), NewId(), NewId());
        await _embeddings.DeleteAsync(old, 1);
        await _embeddings.DeleteAsync(recent, 2);
        await _embeddings.ApplyAsync(CollectionsEventType.CARD_CREATED, NewCard(live, "Rex"), 3);
        await other.DeleteAsync(others, 1);
        await SetDeletedDaysAgoAsync(15, old, others);
        await SetDeletedDaysAgoAsync(13, recent);

        await _embeddings.DeleteAsync(last, 4);

        Assert.Null(await _embeddings.FindAsync(old));
        Assert.NotNull(await _embeddings.FindAsync(recent));
        Assert.NotNull(await _embeddings.FindAsync(live));
        Assert.NotNull(await _embeddings.FindAsync(last));
        Assert.NotNull(await other.FindAsync(others));
    }

    private Task SetDeletedDaysAgoAsync(int days, params string[] ids) => postgres.ScalarAsync<object>(
        "UPDATE search.card_embeddings SET deleted_at = now() - make_interval(days => $1) WHERE card_id = ANY($2)", days, ids);
}
