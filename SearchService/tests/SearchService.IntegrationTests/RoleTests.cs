using Microsoft.EntityFrameworkCore;
using Npgsql;
using SaveApp.Search.IntegrationTests.Support;

namespace SaveApp.Search.IntegrationTests;

/// <summary>What <c>search_service</c> may do in the shared database: only its own schema.</summary>
[Collection(PostgresCollection.Name)]
public class RoleTests(PostgresFixture postgres)
{
    // The privilege error comes before Postgres looks the table up, so CollectionsService's tables needn't exist here.
    [Theory]
    [InlineData("SELECT count(*) FROM collections.cards")]
    [InlineData("SELECT count(*) FROM collections_read.cards_v1")]
    [InlineData("SELECT count(*) FROM collections_read.collections_v1")]
    [InlineData("CREATE SCHEMA intruder")]
    [InlineData("CREATE TABLE public.intruder (id int)")]
    public async Task OtherSchemas_AreOffLimits(string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => postgres.ScalarAsync<object>(sql));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task TheService_IsNotASuperuser_NorAReaderOfTheViews()
    {
        Assert.Equal("search_service", await postgres.ScalarAsync<string>("SELECT current_user::text"));
        Assert.False(await postgres.ScalarAsync<bool>(
            "SELECT rolsuper OR pg_has_role('shared_reader', 'member') FROM pg_roles WHERE rolname = current_user"));
    }

    [Fact]
    public async Task TheMigration_MatchesTheModel()
    {
        await using var db = postgres.CreateContext(PostgresFixture.CreateUser());

        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
