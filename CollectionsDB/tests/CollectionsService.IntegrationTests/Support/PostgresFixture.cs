using SaveApp.Users;
using CollectionsDB.Persistence;
using CollectionsDB.Persistence.Repositories;
using CollectionsDB.Services.Embeddings;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using DotNet.Testcontainers.Builders;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CollectionsService.IntegrationTests.Support;

/// <summary>
/// One Postgres container for the whole run, set up like the AppHost's: the project's pgvector image, the real
/// init script (database, <c>collections_service</c> role, <c>collections</c> schema), then migrations and the
/// trigger SQL applied as <c>collections_service</c>, as Program.cs does at startup.
/// Tests don't reset the database: each one uses fresh user ids, and the tenant query filters keep them apart.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    /// <summary>Override with COLLECTIONS_TEST_POSTGRES_IMAGE (any Postgres image with pgvector installed).</summary>
    public static readonly string Image =
        Environment.GetEnvironmentVariable("COLLECTIONS_TEST_POSTGRES_IMAGE") ?? "postgres-vector:latest";

    private const string ServicePassword = "integration-test-password";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image)
        .WithDatabase("collections")
        .WithEnvironment("COLLECTIONS_SERVICE_PASSWORD", ServicePassword)
        .WithResourceMapping(
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "init", "10-collections.sh")),
            FilePath.Of("/docker-entrypoint-initdb.d/10-collections.sh"))
        .Build();

    private ApiFactory? _api;

    /// <summary>The service's own least-privilege login, like the AppHost's connection string.</summary>
    public string ServiceConnectionString { get; private set; } = "";

    /// <summary>The in-memory API host (the real Program.cs), started on first use.</summary>
    public ApiFactory Api => _api ??= new ApiFactory(ServiceConnectionString);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        ServiceConnectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Username = "collections_service",
            Password = ServicePassword,
        }.ConnectionString;

        await using var db = CreateContext("migrator");
        await db.Database.MigrateAsync();
        db.Database.ApplySqlScripts();
    }

    public async Task DisposeAsync()
    {
        if (_api is not null) await _api.DisposeAsync();
        await _container.DisposeAsync();
    }

    public static DbContextOptions<CollectionsDBContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<CollectionsDBContext>()
            .UseNpgsql(connectionString, o => o
                .UseVector()
                .MigrationsHistoryTable("__EFMigrationsHistory", CollectionsDBContext.Schema))
            .Options;

    /// <summary>A context acting as <paramref name="userId"/>, like one HTTP request with that X-Profile.</summary>
    public CollectionsDBContext CreateContext(string userId)
    {
        var user = new CurrentUser(new HttpContextAccessor(), NullLogger<CurrentUser>.Instance);
        user.Set(userId);
        return new CollectionsDBContext(Options(ServiceConnectionString), user);
    }

    public UserScope As(string userId) => new(this, userId);

    /// <summary>Raw SQL as the service role (for checks EF can't express, e.g. backdating tombstones).</summary>
    public async Task<T?> ScalarAsync<T>(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(ServiceConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters) command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    public Task<int> ExecuteAsync(string sql, params object[] parameters) =>
        ScalarAsync<int>($"WITH changed AS ({sql} RETURNING 1) SELECT count(*)::int FROM changed", parameters);

    public static EmbeddingService FakeEmbeddings() =>
        new(new HttpClient(new FakeEmbeddingHandler()), new ConfigurationBuilder().Build());
}

/// <summary>One user's repositories over one context (one "request").</summary>
public sealed class UserScope(PostgresFixture fixture, string userId) : IAsyncDisposable
{
    public string UserId { get; } = userId;
    public CollectionsDBContext Db { get; } = fixture.CreateContext(userId);

    /// <summary>The events this scope's repository writes published (recorded, not sent; committed ones only).</summary>
    public RecordingEventPublisher Events => _events ??= new RecordingEventPublisher(Db, UserId);
    private RecordingEventPublisher? _events;

    public ICollectionsRepository Collections => new EfCollectionsRepository(Db, PostgresFixture.FakeEmbeddings(), Events);

    public EfSyncRepository Sync => new(Db, User());

    /// <summary>The application services over the real repositories, as the DI container wires them.</summary>
    public CollectionsDB.Application.Collections.CollectionsService Service =>
        new(Collections, PostgresFixture.FakeEmbeddings(), User(),
            NullLogger<CollectionsDB.Application.Collections.CollectionsService>.Instance);

    public CollectionsDB.Application.Sync.SyncService SyncService => new(Sync, Service);

    private CurrentUser User()
    {
        var user = new CurrentUser(new HttpContextAccessor(), NullLogger<CurrentUser>.Instance);
        user.Set(UserId);
        return user;
    }

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
