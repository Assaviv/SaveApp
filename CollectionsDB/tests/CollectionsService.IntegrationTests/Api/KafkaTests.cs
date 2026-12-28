using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CollectionsService.IntegrationTests.Support;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using SaveApp.Contracts;
using Testcontainers.Kafka;

namespace CollectionsService.IntegrationTests.Api;

public sealed class KafkaFixture : IAsyncLifetime
{
    private readonly KafkaContainer _container = new KafkaBuilder("apache/kafka:4.1.0")
        .WithEnvironment("KAFKA_HEAP_OPTS", "-Xmx512m -Xms256m").Build();

    public string Servers => _container.GetBootstrapAddress();
    public Task InitializeAsync() => _container.StartAsync();
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

/// <summary>The real Program.cs, CAP and a real Kafka. Each test has its own topic.</summary>
[Collection(PostgresCollection.Name)]
public class KafkaTests(PostgresFixture postgres, KafkaFixture kafka) : IClassFixture<KafkaFixture>
{
    [Fact]
    public async Task TheLargestCard_ReachesKafka_KeyedByTheUser_WithoutNullEventFields()
    {
        var topic = $"events-{Guid.NewGuid()}";
        await using var api = new ApiFactory(postgres.ServiceConnectionString, kafka.Servers, topic);
        var user = Data.NewUser();
        var client = api.ClientFor(user);
        var collectionId = Data.NewId();
        (await client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = collectionId, Title = "Pets", Description = "", Emoji = "🐶" }, ApiFactory.Json)).EnsureSuccessStatusCode();

        // The most text the API accepts, in the characters that take the most bytes. Then one character more.
        var text = string.Concat(Enumerable.Repeat("😀", 75_000));
        CardRequest Card(string key) => new() { Id = Data.NewId(), CardType = CardType.STORY, Key = key, Value = text, Rank = new string('<', 100_000) };
        var largest = await client.PostAsJsonAsync($"api/Collections/{collectionId}/Cards", Card(""), ApiFactory.Json);
        var tooLong = await client.PostAsJsonAsync($"api/Collections/{collectionId}/Cards", Card("x"), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, largest.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        var events = Consume(topic, 2);
        Assert.All(events, e => Assert.Equal(user, e.Key));
        Assert.All(events, e => Assert.DoesNotContain(e.Event.EnumerateObject(), p => p.Value.ValueKind == JsonValueKind.Null));
        var card = events.Single(e => e.Event.TryGetProperty("card", out _)).Event.GetProperty("card");
        Assert.True(text == card.GetProperty("value").GetString());
    }

    [Fact]
    public async Task ATopicTheBrokerMadeWithOnePartition_GrowsToThree()
    {
        var topic = $"events-{Guid.NewGuid()}";
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = kafka.Servers }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }]);

        await using var api = new ApiFactory(postgres.ServiceConnectionString, kafka.Servers, topic);
        api.CreateClient();

        int Partitions() => admin.GetMetadata(topic, TimeSpan.FromSeconds(5)).Topics.Single().Partitions.Count;
        for (var i = 0; i < 60 && Partitions() < 3; i++) await Task.Delay(500);
        Assert.Equal(3, Partitions());
    }

    [Fact]
    public async Task AnIdTooLongForAnEvent_IsRefused()
    {
        var client = postgres.Api.ClientFor(Data.NewUser());
        var id = new string('x', 101);

        var collection = await client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = id, Title = "Pets", Description = "", Emoji = "🐶" }, ApiFactory.Json);
        var card = await client.PostAsJsonAsync($"api/Collections/{Data.NewId()}/Cards",
            new CardRequest { Id = id, CardType = CardType.STORY, Key = "k", Value = "v", Rank = "a0" }, ApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, collection.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, card.StatusCode);
    }

    private List<(string Key, JsonElement Event)> Consume(string topic, int count)
    {
        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = kafka.Servers, GroupId = topic, AutoOffsetReset = AutoOffsetReset.Earliest, TopicMetadataRefreshIntervalMs = 1000
        }).Build();
        consumer.Subscribe(topic);
        var events = new List<(string, JsonElement)>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (events.Count < count && DateTime.UtcNow < deadline)
        {
            if (consumer.Consume(TimeSpan.FromSeconds(1)) is { Message: { } m }) events.Add((m.Key, JsonDocument.Parse(m.Value).RootElement));
        }
        Assert.Equal(count, events.Count);
        return events;
    }
}
