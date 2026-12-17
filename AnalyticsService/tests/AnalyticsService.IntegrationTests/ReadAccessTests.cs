using System.Net;
using Npgsql;
using SaveApp.Analytics.IntegrationTests.Support;
using SaveApp.Contracts;

namespace SaveApp.Analytics.IntegrationTests;

/// <summary>What analytics_service may read of CollectionsService's data: its read views, only the user's rows, no media.</summary>
[Collection(PostgresCollection.Name)]
public class ReadAccessTests(PostgresFixture fixture)
{
    private static string NewUser() => $"user-{Guid.NewGuid()}";

    [Theory]
    [InlineData("SELECT count(*) FROM collections.cards")]
    [InlineData("SELECT count(*) FROM collections.collections")]
    [InlineData("SELECT count(*) FROM collections.card_embeddings")]
    public async Task CollectionsTables_AreNotReadable(string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => fixture.AnalyticsScalarAsync(sql, NewUser()));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task Views_ShowOnlyTheUserInAppUserId()
    {
        var owner = NewUser();
        var id = await fixture.CreateCollectionAsync(owner, "Mine");
        await fixture.CreateCardAsync(owner, id, CardType.KEY_VALUE, "Score", "10");

        Assert.Equal(1L, await fixture.AnalyticsScalarAsync("SELECT count(*) FROM collections_read.cards_v1", owner));
        Assert.Equal(1L, await fixture.AnalyticsScalarAsync("SELECT count(*) FROM collections_read.collections_v1", owner));
        Assert.Equal(0L, await fixture.AnalyticsScalarAsync("SELECT count(*) FROM collections_read.cards_v1", NewUser()));
        // No app.user_id: empty, never everyone's rows.
        Assert.Equal(0L, await fixture.AnalyticsScalarAsync("SELECT count(*) FROM collections_read.cards_v1"));
    }

    [Fact]
    public async Task Views_NeverExposeMediaValues()
    {
        var user = NewUser();
        var id = await fixture.CreateCollectionAsync(user, "Photos");
        await fixture.CreateCardAsync(user, id, CardType.IMAGE, "Beach", "data:image/webp;base64,AAAA");

        Assert.Equal(1L, await fixture.AnalyticsScalarAsync(
            "SELECT count(*) FROM collections_read.cards_v1 WHERE card_type = 'IMAGE' AND value IS NULL", user));
    }

    [Fact]
    public async Task Views_AreReadOnly()
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            fixture.AnalyticsScalarAsync("DELETE FROM collections_read.cards_v1", NewUser()));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task ARequestWithoutXProfile_Is401()
    {
        var response = await fixture.Api.CreateClient().GetAsync("api/Analytics/overview");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
