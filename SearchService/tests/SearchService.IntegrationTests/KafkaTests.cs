using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using System.Text;
using CollectionsService.IntegrationTests.Support;
using Confluent.Kafka;
using DotNetCore.CAP;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SaveApp.Contracts;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Events;
using SaveApp.Search.IntegrationTests.Support;
using Testcontainers.Kafka;
using CapHeaders = DotNetCore.CAP.Messages.Headers;
using PostgresCollection = SaveApp.Search.IntegrationTests.Support.PostgresCollection;
using PostgresFixture = SaveApp.Search.IntegrationTests.Support.PostgresFixture;

namespace SaveApp.Search.IntegrationTests;

public sealed class KafkaFixture : IAsyncLifetime
{
    private readonly KafkaContainer _container = new KafkaBuilder("apache/kafka:4.1.0")
        .WithEnvironment("KAFKA_HEAP_OPTS", "-Xmx512m -Xms256m").Build();

    public string Servers => _container.GetBootstrapAddress();
    public Task InitializeAsync() => _container.StartAsync();
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

/// <summary>SearchService's real Program.cs, consuming from the container.</summary>
public sealed class SearchApi(string connectionString, string kafka, FakeEmbedder embedder) : WebApplicationFactory<CardEventsSubscriber>
{
    public const int MaxTries = 5;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("SearchDB:ConnectionString", connectionString);
        builder.UseSetting("ConnectionStrings:kafka", kafka);
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient<EmbeddingService>().ConfigurePrimaryHttpMessageHandler(() => embedder);
            // CAP tries 3 times in a row, then a retry pass every FailedRetryInterval takes over. Short, so a test sees both.
            services.PostConfigure<CapOptions>(o =>
            {
                o.FailedRetryCount = MaxTries;
                o.FailedRetryInterval = 1;
                o.FallbackWindowLookbackSeconds = 1;
            });
        });
    }
}

/// <summary>Real CAP on both sides of a real Kafka.</summary>
[Collection(PostgresCollection.Name)]
public class KafkaTests(PostgresFixture postgres, KafkaFixture kafka) : IClassFixture<KafkaFixture>
{
    [Fact]
    public async Task Events_FromCollectionsService_AreIndexed_AndBadOnesDontBlockTheRest()
    {
        var gaveUp = 0L;
        using var meters = new MeterListener();
        meters.InstrumentPublished = (instrument, l) => { if (instrument.Name == "search.events.gave_up") l.EnableMeasurementEvents(instrument); };
        meters.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref gaveUp, value));
        meters.Start();

        // Published by CollectionsService's real Program.cs, before SearchService has ever run: it must start from the earliest event.
        await using var collections = new ApiFactory(postgres.CollectionsConnectionString, kafka.Servers);
        var user = $"user-{Guid.NewGuid()}";
        var client = collections.ClientFor(user);
        var collectionId = Guid.NewGuid().ToString();
        (await client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = collectionId, Title = "Pets", Description = "", Emoji = "🐶" }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var kept = await CreateCardAsync("Rex הכלב");
        var deleted = await CreateCardAsync("Luna");
        (await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"api/Collections/{collectionId}/Cards")
        {
            Content = JsonContent.Create(new { cardId = deleted })
        })).EnsureSuccessStatusCode();
        await ProduceAsync("""{"type":"CARD_PINNED","userId":"u"}""");
        await ProduceAsync("""{"type":"CARD_CREATED","userId":"u","version":1}"""); // no card: fails on every try
        await ProduceAsync("not json");

        // The embedder times out, as HttpClient reports it, for longer than CAP's first 3 tries. The event must not be lost.
        var embedder = new FakeEmbedder();
        var calls = 0;
        embedder.BeforeAnswer = () => Interlocked.Increment(ref calls) <= 4 ? throw new TaskCanceledException("timeout") : Task.CompletedTask;
        await using var search = new SearchApi(postgres.SearchConnectionString, kafka.Servers, embedder);
        Assert.True((await search.CreateClient().GetAsync("health")).IsSuccessStatusCode);

        await EventuallyAsync(1L, () => postgres.ScalarAsync<long>(
            "SELECT count(*) FROM search.cards WHERE user_id = $1 AND card_id = $2 AND card ->> 'value' = 'Rex הכלב' AND embedding IS NOT NULL", user, kept));
        await EventuallyAsync(1L, () => postgres.ScalarAsync<long>(
            "SELECT count(*) FROM search.cards WHERE user_id = $1 AND card_id = $2 AND deleted_at IS NOT NULL", user, deleted));
        await EventuallyAsync(1L, () => ReceivedAsync("Succeeded", "%CARD_PINNED%"));
        await EventuallyAsync(2L, () => postgres.ScalarAsync<long>("SELECT count(*) FROM search.received WHERE \"StatusName\" = 'Failed' AND \"Retries\" >= $1", SearchApi.MaxTries));
        await EventuallyAsync(2L, () => Task.FromResult(Interlocked.Read(ref gaveUp)));
        // Every other message was handled: the collection, both creates, the delete and the unknown type.
        Assert.Equal(5L, await ReceivedAsync("Succeeded", "%"));

        async Task<string> CreateCardAsync(string value)
        {
            var card = new CardRequest { Id = Guid.NewGuid().ToString(), CardType = CardType.KEY_VALUE, Key = "Dog", Value = value, Rank = "a0" };
            (await client.PostAsJsonAsync($"api/Collections/{collectionId}/Cards", card, ApiFactory.Json)).EnsureSuccessStatusCode();
            return card.Id;
        }
    }

    private Task<long> ReceivedAsync(string status, string content) => postgres.ScalarAsync<long>(
        "SELECT count(*) FROM search.received WHERE \"Group\" = 'search.v1' AND \"StatusName\" = $1 AND \"Content\" LIKE $2", status, content);

    /// <summary>A message CollectionsService can't send today, with the two headers CAP needs to accept it.</summary>
    private async Task ProduceAsync(string body)
    {
        using var producer = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = kafka.Servers }).Build();
        await producer.ProduceAsync(CardEventsSubscriber.Topic, new Message<string, string>
        {
            Key = "u", Value = body,
            Headers = new Headers
            {
                { CapHeaders.MessageId, Encoding.UTF8.GetBytes(Random.Shared.NextInt64().ToString()) },
                { CapHeaders.MessageName, Encoding.UTF8.GetBytes(CardEventsSubscriber.Topic) }
            }
        });
    }

    private static async Task EventuallyAsync(long expected, Func<Task<long>> actual)
    {
        for (var i = 0; i < 120 && await actual() != expected; i++) await Task.Delay(500);
        Assert.Equal(expected, await actual());
    }
}
