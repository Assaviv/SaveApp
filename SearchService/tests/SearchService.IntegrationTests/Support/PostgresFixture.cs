using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Persistence;
using DotNet.Testcontainers.Builders;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SaveApp.Contracts;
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
/// each service's migrations as its own role (CollectionsService's create the read views too). Never reset: each test uses fresh user ids.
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
        await using var collections = CreateCollectionsContext("migrator");
        await collections.Database.MigrateAsync();
        collections.Database.ApplySqlScripts();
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

    /// <summary>CollectionsService's context acting as <paramref name="userId"/>, to store cards as it would.</summary>
    public CollectionsDBContext CreateCollectionsContext(string userId)
    {
        var user = CreateUser();
        user.Set(userId);
        return new CollectionsDBContext(new DbContextOptionsBuilder<CollectionsDBContext>()
            .UseNpgsql(CollectionsConnectionString, o => o.UseVector().MigrationsHistoryTable("__EFMigrationsHistory", CollectionsDBContext.Schema))
            .Options, user);
    }

    /// <summary>A card stored by CollectionsService in a new collection. No event is sent.</summary>
    public async Task<Card> AddCardAsync(string userId, CardType type, string key, string valueJson)
    {
        await using var db = CreateCollectionsContext(userId);
        var collection = new Collection { Id = Guid.NewGuid().ToString(), Title = "Pets", Description = "", Emoji = "🐶" };
        var card = new Card
        {
            Id = Guid.NewGuid().ToString(), CollectionId = collection.Id, Key = key, CardType = type, Rank = "a0",
            Value = JsonDocument.Parse(valueJson).RootElement
        };
        db.Collections.Add(collection);
        db.Cards.Add(card);
        await db.SaveChangesAsync();
        return card;
    }

    /// <summary>A card deleted by CollectionsService. No event is sent.</summary>
    public async Task DeleteCardAsync(string userId, string cardId)
    {
        await using var db = CreateCollectionsContext(userId);
        await db.Cards.Where(c => c.Id == cardId).ExecuteDeleteAsync();
    }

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
