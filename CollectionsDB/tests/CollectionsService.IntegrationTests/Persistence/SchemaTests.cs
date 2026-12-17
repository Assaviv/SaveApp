using CollectionsDB.Persistence;
using CollectionsService.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CollectionsService.IntegrationTests.Persistence;

/// <summary>The database the service builds for itself, as its own least-privilege role.</summary>
[Collection(PostgresCollection.Name)]
public class SchemaTests(PostgresFixture fixture)
{
    [Fact]
    public async Task ServiceLogsInAsItsOwnRole_NotTheSuperuser()
    {
        Assert.Equal("collections_service", await fixture.ScalarAsync<string>("SELECT current_user::text"));
        Assert.False(await fixture.ScalarAsync<bool>("SELECT rolsuper FROM pg_roles WHERE rolname = current_user"));
    }

    [Fact]
    public async Task MigrationsCreateEveryTableInTheCollectionsSchema()
    {
        var tables = await fixture.ScalarAsync<string[]>(
            "SELECT array_agg(table_name::text ORDER BY table_name) FROM information_schema.tables WHERE table_schema = 'collections'" +
            " AND table_name NOT IN ('published', 'received')"); // CAP's, created by the host's startup (EventOutboxApiTests)

        Assert.Equal(
            ["__EFMigrationsHistory", "card_embeddings", "cards", "collections", "tombstones", "user_versions"],
            tables!);
        Assert.Equal(0L, await fixture.ScalarAsync<long>(
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'"));
    }

    [Fact]
    public async Task NoMigrationIsPending()
    {
        await using var db = fixture.CreateContext(Data.NewUser());

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task SqlScripts_AreIdempotent_AndInstallTheTriggers()
    {
        await using var db = fixture.CreateContext(Data.NewUser());

        db.Database.ApplySqlScripts(); // second run, as on every restart

        var triggers = await fixture.ScalarAsync<string[]>("""
            SELECT array_agg(tgname::text ORDER BY tgname) FROM pg_trigger t
            JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'collections' AND NOT t.tgisinternal
            """);
        Assert.Equal(["cards_tombstone", "cards_version", "collections_tombstone", "collections_version"], triggers!);
    }

    [Fact]
    public async Task ServiceRole_CannotCreateOutsideItsSchema()
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            fixture.ScalarAsync<int>("CREATE TABLE public.intruder (id int)"));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }
}
