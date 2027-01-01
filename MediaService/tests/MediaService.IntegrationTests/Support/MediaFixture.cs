using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using SaveApp.Media.Files;
using SaveApp.Media.Persistence;
using SaveApp.Users;
using Testcontainers.PostgreSql;

namespace SaveApp.Media.IntegrationTests.Support;

[CollectionDefinition(Name)]
public sealed class MediaCollection : ICollectionFixture<MediaFixture>
{
    public const string Name = "Media";
}

/// <summary>
/// One Postgres (the pgvector image and the real init scripts) and one SeaweedFS, set up like the AppHost's, and the
/// service's real Program.cs. Never reset: each test uses fresh user ids.
/// </summary>
public sealed class MediaFixture : IAsyncLifetime
{
    /// <summary>Override with COLLECTIONS_TEST_POSTGRES_IMAGE (any Postgres image with pgvector installed).</summary>
    private static readonly string PostgresImage =
        Environment.GetEnvironmentVariable("COLLECTIONS_TEST_POSTGRES_IMAGE") ?? "postgres-vector:latest";

    private const string Password = "integration-test-password";
    private const ushort S3Port = 8333;

    private readonly PostgreSqlContainer _postgres = Directory
        .GetFiles(Path.Combine(AppContext.BaseDirectory, "init"), "*.sh")
        .Aggregate(
            new PostgreSqlBuilder(PostgresImage)
                .WithDatabase("collections")
                .WithEnvironment("COLLECTIONS_SERVICE_PASSWORD", Password)
                .WithEnvironment("ANALYTICS_SERVICE_PASSWORD", Password)
                .WithEnvironment("SEARCH_SERVICE_PASSWORD", Password)
                .WithEnvironment("MEDIA_SERVICE_PASSWORD", Password),
            (builder, script) => builder.WithResourceMapping(File.ReadAllBytes(script),
                FilePath.Of($"/docker-entrypoint-initdb.d/{Path.GetFileName(script)}")))
        .Build();

    // The image and arguments of AppHost.cs: change them together.
    private readonly IContainer _store = new ContainerBuilder("chrislusf/seaweedfs:4.59")
        .WithCommand("server", "-s3", "-ip=localhost", "-ip.bind=0.0.0.0", "-master.telemetry=false")
        .WithEnvironment("AWS_ACCESS_KEY_ID", "test-key")
        .WithEnvironment("AWS_SECRET_ACCESS_KEY", Password)
        .WithPortBinding(S3Port, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(S3Port).ForPath("/healthz")))
        .Build();

    public MediaApi Api { get; private set; } = null!;

    public string ConnectionString =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Username = "media_service", Password = Password }.ConnectionString;

    /// <summary>The store's own address. The gateway removes <c>/api/files</c> and sends the rest here.</summary>
    public HttpClient Store { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _store.StartAsync());
        var endpoint = $"http://localhost:{_store.GetMappedPublicPort(S3Port)}";
        Store = new HttpClient { BaseAddress = new Uri(endpoint) };
        Api = new MediaApi(ConnectionString, endpoint, Password);
        _ = Api.Server; // starts it: migrations and the bucket
    }

    public async Task DisposeAsync()
    {
        if (Api is not null) await Api.DisposeAsync();
        Store?.Dispose();
        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _store.DisposeAsync().AsTask());
    }

    public MediaDbContext CreateContext(string userId)
    {
        var user = CreateUser(userId);
        return new MediaDbContext(new DbContextOptionsBuilder<MediaDbContext>().UseNpgsql(ConnectionString).Options, user);
    }

    public static CurrentUser CreateUser(string userId)
    {
        var user = new CurrentUser(new HttpContextAccessor(), NullLogger<CurrentUser>.Instance);
        user.Set(userId);
        return user;
    }

    /// <summary>A store nobody listens on.</summary>
    public static FileStore CreateDeadStore() => new(Options.Create(new MediaOptions
    {
        Store = new StoreOptions { Endpoint = "http://localhost:1", AccessKey = "key", SecretKey = "secret" }
    }));
}
