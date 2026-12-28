using DotNet.Testcontainers.Builders;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SaveApp.Search.Persistence;
using SaveApp.Users;
using Testcontainers.PostgreSql;

namespace SaveApp.Search.IntegrationTests.Support;

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Postgres";
}

/// <summary>
/// One Postgres container for the run, set up like the AppHost's: the pgvector image and the real init scripts, then
/// SearchService's migration as <c>search_service</c>. Never reset: each test uses fresh user ids.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    /// <summary>Override with COLLECTIONS_TEST_POSTGRES_IMAGE (any Postgres image with pgvector installed).</summary>
    private static readonly string Image =
        Environment.GetEnvironmentVariable("COLLECTIONS_TEST_POSTGRES_IMAGE") ?? "postgres-vector:latest";

    private const string Password = "integration-test-password";

    private readonly PostgreSqlContainer _container = Directory
        .GetFiles(Path.Combine(AppContext.BaseDirectory, "init"), "*.sh")
        .Aggregate(
            new PostgreSqlBuilder(Image)
                .WithDatabase("collections")
                .WithEnvironment("COLLECTIONS_SERVICE_PASSWORD", Password)
                .WithEnvironment("ANALYTICS_SERVICE_PASSWORD", Password)
                .WithEnvironment("SEARCH_SERVICE_PASSWORD", Password),
            (builder, script) => builder.WithResourceMapping(File.ReadAllBytes(script),
                FilePath.Of($"/docker-entrypoint-initdb.d/{Path.GetFileName(script)}")))
        .Build();

    public string CollectionsConnectionString => ConnectionString("collections_service");
    public string SearchConnectionString => ConnectionString("search_service");

    private string ConnectionString(string role) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Username = role, Password = Password }.ConnectionString;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var db = CreateContext(CreateUser());
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public static CurrentUser CreateUser() => new(new HttpContextAccessor(), NullLogger<CurrentUser>.Instance);

    public SearchDbContext CreateContext(ICurrentUser user) => new(
        new DbContextOptionsBuilder<SearchDbContext>()
            .UseNpgsql(SearchConnectionString, o => o.UseVector().MigrationsHistoryTable("__EFMigrationsHistory", SearchDbContext.Schema))
            .Options,
        user);

    /// <summary>One scalar query as <c>search_service</c>.</summary>
    public async Task<T?> ScalarAsync<T>(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(SearchConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters) command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }
}
