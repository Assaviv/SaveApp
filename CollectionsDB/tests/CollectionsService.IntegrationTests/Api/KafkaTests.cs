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
    public async Task LongText_ReachesKafkaWhole_KeyedByTheUser_WithoutNullEventFields()
    {
        var topic = $"events-{Guid.NewGuid()}";
        await using var api = new ApiFactory(postgres.ServiceConnectionString, kafka.Servers, topic);
        var user = Data.NewUser();
        var client = api.ClientFor(user);
        var collectionId = Data.NewId();
        (await client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = collectionId, Title = "Pets", Description = "", Emoji = "🐶" }, ApiFactory.Json)).EnsureSuccessStatusCode();

        // Random letters, so lz4 can't squeeze the events under a smaller limit. The last one is close to the API's 30 MB body limit.
        var random = new Random(1);
        string Hebrew(int length) => string.Create(length, random, (span, r) => { foreach (ref var c in span) c = (char)r.Next('א', 'ת' + 1); });
        var texts = new[] { Hebrew(300_000), Hebrew(14_000_000) };
        var key = Hebrew(100_000);
        foreach (var text in texts)
        {
            (await client.PostAsJsonAsync($"api/Collections/{collectionId}/Cards", new CardRequest
            {
                Id = Data.NewId(), CardType = CardType.STORY, Key = key, Value = text, Rank = "a0"
            }, ApiFactory.Json)).EnsureSuccessStatusCode();
        }

        var events = Consume(topic, 3);
        Assert.All(events, e => Assert.Equal(user, e.Key));
        Assert.All(events, e => Assert.DoesNotContain(e.Event.EnumerateObject(), p => p.Value.ValueKind == JsonValueKind.Null));
        var cards = events.Where(e => e.Event.TryGetProperty("card", out _)).Select(e => e.Event.GetProperty("card")).ToList();
        Assert.All(cards, c => Assert.True(key == c.GetProperty("key").GetString()));
        Assert.True(texts.ToHashSet().SetEquals(cards.Select(c => c.GetProperty("value").GetString()!)));   // not Equal: it would print 14 MB
        Assert.All(events, e => Assert.False(e.Event.TryGetProperty("valueOmitted", out _)));
    }

    [Fact]
    public async Task ATopicTheBrokerMade_GetsThreePartitions_AndTheSizeLimit()
    {
        var topic = $"events-{Guid.NewGuid()}";
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = kafka.Servers }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }]);

        await using var api = new ApiFactory(postgres.ServiceConnectionString, kafka.Servers, topic);
        api.CreateClient();

        int Partitions() => admin.GetMetadata(topic, TimeSpan.FromSeconds(5)).Topics.Single().Partitions.Count;
        for (var i = 0; i < 60 && Partitions() < 3; i++) await Task.Delay(500);
        Assert.Equal(3, Partitions());

        async Task<string> SizeLimit() => (await admin.DescribeConfigsAsync([new ConfigResource { Type = ResourceType.Topic, Name = topic }]))
            .Single().Entries["max.message.bytes"].Value;
        for (var i = 0; i < 60 && await SizeLimit() != "100000000"; i++) await Task.Delay(500);
        Assert.Equal("100000000", await SizeLimit());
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
