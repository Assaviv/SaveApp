using System.Text.Json;
using System.Text.Json.Serialization;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Persistence;
using DotNet.Testcontainers.Builders;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SaveApp.Analytics.Api;
using SaveApp.Users;
using SaveApp.Contracts;
using Testcontainers.PostgreSql;

namespace SaveApp.Analytics.IntegrationTests.Support;

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Postgres";
}

/// <summary>
/// One Postgres container for the run, set up like the AppHost's: the pgvector image and the real init scripts (roles,
/// schemas, grants), then CollectionsService's migrations and SQL (triggers, read views) as <c>collections_service</c>.
/// Cards are seeded as CollectionsService stores them; AnalyticsService runs as <c>analytics_service</c>.
/// Tests never reset the database: each one uses fresh user ids.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    /// <summary>Override with COLLECTIONS_TEST_POSTGRES_IMAGE (any Postgres image with pgvector installed).</summary>
    private static readonly string Image =
        Environment.GetEnvironmentVariable("COLLECTIONS_TEST_POSTGRES_IMAGE") ?? "postgres-vector:latest";

    private const string CollectionsPassword = "collections-test-password";
    private const string AnalyticsPassword = "analytics-test-password";

    private readonly PostgreSqlContainer _container = Directory
        .GetFiles(Path.Combine(AppContext.BaseDirectory, "init"), "*.sh")
        .Aggregate(
            new PostgreSqlBuilder(Image)
                .WithDatabase("collections")
                .WithEnvironment("COLLECTIONS_SERVICE_PASSWORD", CollectionsPassword)
                .WithEnvironment("ANALYTICS_SERVICE_PASSWORD", AnalyticsPassword)
                .WithEnvironment("SEARCH_SERVICE_PASSWORD", "unused") // 30-search.sh needs one
                .WithEnvironment("MEDIA_SERVICE_PASSWORD", "unused"), // 40-media.sh too
            (builder, script) => builder.WithResourceMapping(File.ReadAllBytes(script),
                FilePath.Of($"/docker-entrypoint-initdb.d/{Path.GetFileName(script)}")))
        .Build();

    private AnalyticsApi? _api;

    public string CollectionsConnectionString { get; private set; } = "";
    public string AnalyticsConnectionString { get; private set; } = "";

    /// <summary>The in-memory AnalyticsService (the real Program.cs), started on first use.</summary>
    public AnalyticsApi Api => _api ??= new AnalyticsApi(AnalyticsConnectionString);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var admin = _container.GetConnectionString();
        CollectionsConnectionString = new NpgsqlConnectionStringBuilder(admin) { Username = "collections_service", Password = CollectionsPassword }.ConnectionString;
        AnalyticsConnectionString = new NpgsqlConnectionStringBuilder(admin) { Username = "analytics_service", Password = AnalyticsPassword }.ConnectionString;

        await using var db = CreateContext("migrator");
        await db.Database.MigrateAsync();
        db.Database.ApplySqlScripts();
    }

    public async Task DisposeAsync()
    {
        if (_api is not null) await _api.DisposeAsync();
        await _container.DisposeAsync();
    }

    /// <summary>CollectionsService's context acting as <paramref name="userId"/> (its query filters and UserId stamping).</summary>
    private CollectionsDBContext CreateContext(string userId)
    {
        var user = new CurrentUser(new HttpContextAccessor(), NullLogger<CurrentUser>.Instance);
        user.Set(userId);
        var options = new DbContextOptionsBuilder<CollectionsDBContext>()
            .UseNpgsql(CollectionsConnectionString, o => o
                .MigrationsHistoryTable("__EFMigrationsHistory", CollectionsDBContext.Schema))
            .Options;
        return new CollectionsDBContext(options, user);
    }

    public async Task<string> CreateCollectionAsync(string userId, string title)
    {
        await using var db = CreateContext(userId);
        var collection = new Collection { Id = Guid.NewGuid().ToString(), Title = title, Description = "", Emoji = "📊" };
        db.Collections.Add(collection);
        await db.SaveChangesAsync();
        return collection.Id;
    }

    public async Task CreateCardAsync(string userId, string collectionId, CardType type, string key, object? value,
        bool archived = false, bool favorite = false, DateTimeOffset? createdAt = null)
    {
        await using var db = CreateContext(userId);
        var card = new Card
        {
            CollectionId = collectionId, Key = key, Value = JsonSerializer.SerializeToElement(value), CardType = type, Rank = "a0",
            IsArchived = archived, IsFavorite = favorite,
        };
        if (createdAt is not null) card.CreatedAt = createdAt.Value; // else the DB default now()
        db.Cards.Add(card);
        await db.SaveChangesAsync();
    }

    /// <summary>One scalar query as <c>analytics_service</c>, optionally acting as <paramref name="userId"/> (app.user_id).</summary>
    public async Task<object?> AnalyticsScalarAsync(string sql, string? userId = null)
    {
        await using var connection = new NpgsqlConnection(AnalyticsConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        if (userId is not null)
        {
            await using var setUser = new NpgsqlCommand("SELECT set_config('app.user_id', @uid, true)", connection, transaction);
            setUser.Parameters.AddWithValue("uid", userId);
            await setUser.ExecuteNonQueryAsync();
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync();
    }
}

/// <summary>The real AnalyticsService Program.cs against the test container, as <c>analytics_service</c>.</summary>
public sealed class AnalyticsApi(string connectionString) : WebApplicationFactory<AnalyticsController>
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("AnalyticsDB:ConnectionString", connectionString);
    }

    /// <summary>A client whose requests carry the gateway's X-Profile header for <paramref name="userId"/>.</summary>
    public HttpClient ClientFor(string userId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Profile", JsonSerializer.Serialize(new { id = userId, name = userId }));
        return client;
    }
}
