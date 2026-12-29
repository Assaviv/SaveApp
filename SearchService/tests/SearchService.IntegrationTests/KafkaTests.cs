using System.Net.Http.Json;
using System.Text;
using CollectionsService.IntegrationTests.Support;
using Confluent.Kafka;
using SaveApp.Contracts;
using SaveApp.Search.Events;
using SaveApp.Search.IntegrationTests.Support;
using Testcontainers.Kafka;

namespace SaveApp.Search.IntegrationTests;

/// <summary>Both real services and a real Kafka, a new one per test: the topic names are fixed.</summary>
[Collection(PostgresCollection.Name)]
public class KafkaTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly KafkaContainer _kafka = new KafkaBuilder("apache/kafka:4.1.0")
        .WithEnvironment("KAFKA_HEAP_OPTS", "-Xmx512m -Xms256m").Build();

    private readonly UserEmbeddings _embeddings = new(postgres);
    private readonly FakeEmbeddingHandler _embedder = new();
    private readonly string _collectionId = Guid.NewGuid().ToString();
    private ApiFactory _collections = null!;
    private HttpClient _client = null!;

    private string Servers => _kafka.GetBootstrapAddress();

    public async Task InitializeAsync()
    {
        await _kafka.StartAsync();
        _collections = new ApiFactory(postgres.CollectionsConnectionString, Servers);
        _client = _collections.ClientFor(_embeddings.UserId);
        (await _client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = _collectionId, Title = "Pets", Description = "", Emoji = "🐶" }, ApiFactory.Json)).EnsureSuccessStatusCode();
        await WaitAsync(() => EndOffset(CardEventsConsumer.Topic) == 1);
    }

    public async Task DisposeAsync()
    {
        await _collections.DisposeAsync();
        await _kafka.DisposeAsync();
    }

    [Fact]
    public async Task Outage_CommitsAndDeadLettersNothing_ThenAppliesEveryEvent()
    {
        await using var search = StartSearch();
        await WaitAsync(() => Committed() == 1); // the collection's event

        // What an HttpClient timeout throws.
        _embedder.BeforeAnswer = _ => throw new TaskCanceledException("The request timed out.");
        var cards = new[] { await AddCardAsync("Rex"), await AddCardAsync("Luna") };
        await WaitAsync(() => Tries("health check") >= 4); // more than a card's retries
        Assert.Equal(1, Committed());
        Assert.Equal(0, EndOffset(CardEventsConsumer.DeadLetterTopic));

        _embedder.BeforeAnswer = _ => Task.CompletedTask;
        await WaitAsync(() => Committed() == 3);
        foreach (var id in cards) Assert.NotNull((await _embeddings.FindAsync(id))?.Embedding);
        Assert.Equal(0, EndOffset(CardEventsConsumer.DeadLetterTopic));
    }

    [Fact]
    public async Task OneBadCard_DoesNotHoldUpTheNext_AndGoesToTheDeadLetterTopicWithBrokenJson()
    {
        _embedder.BeforeAnswer = text => text.EndsWith("Bad") ? throw new TaskCanceledException("The request timed out.") : Task.CompletedTask;
        var bad = await AddCardAsync("Bad");
        await WaitAsync(() => EndOffset(CardEventsConsumer.Topic) == 2);
        var good = await AddCardAsync("Good");
        await WaitAsync(() => EndOffset(CardEventsConsumer.Topic) == 3);
        using (var producer = new ProducerBuilder<Null, string>(new ProducerConfig { BootstrapServers = Servers }).Build())
            await producer.ProduceAsync(CardEventsConsumer.Topic, new Message<Null, string> { Value = "not json" });

        await using var search = StartSearch();

        await WaitAsync(() => Tries("Bad") >= 2);
        Assert.Equal(["Dog: Bad", "Dog: Good", "Dog: Bad"], CardTexts().Take(3));
        Assert.NotNull((await _embeddings.FindAsync(good))?.Embedding);
        Assert.Equal(1, Committed()); // up to the bad card, although later events are done

        await WaitAsync(() => Committed() == 4);
        Assert.Equal(4, Tries("Bad")); // once, then 3 retries
        Assert.Null(await _embeddings.FindAsync(bad));
        var dead = ReadDeadLetters(2);
        Assert.Equal("not json", dead[0].Value);
        Assert.Contains(bad, dead[1].Value);
        Assert.All(dead, m => Assert.NotEmpty(Encoding.UTF8.GetString(m.Headers.GetLastBytes("error"))));
    }

    private SearchApi StartSearch()
    {
        var search = new SearchApi(postgres.SearchConnectionString, _embedder, Servers);
        search.CreateClient();
        return search;
    }

    private async Task<string> AddCardAsync(string value)
    {
        var card = new CardRequest { Id = Guid.NewGuid().ToString(), CardType = CardType.KEY_VALUE, Key = "Dog", Value = value, Rank = "a0" };
        (await _client.PostAsJsonAsync($"api/Collections/{_collectionId}/Cards", card, ApiFactory.Json)).EnsureSuccessStatusCode();
        return card.Id;
    }

    private List<string> CardTexts()
    {
        lock (_embedder.Texts) return _embedder.Texts.Select(t => t["search_document: ".Length..]).Where(t => t != "health check").ToList();
    }

    private int Tries(string text)
    {
        lock (_embedder.Texts) return _embedder.Texts.Count(t => t.EndsWith(text));
    }

    /// <summary>The group's committed offset (the topic has one partition), 0 when none.</summary>
    private long Committed()
    {
        using var consumer = Consumer(CardEventsConsumer.Group);
        var offset = consumer.Committed([new TopicPartition(CardEventsConsumer.Topic, 0)], TimeSpan.FromSeconds(10)).Single().Offset;
        return offset == Offset.Unset ? 0 : offset.Value;
    }

    private long EndOffset(string topic)
    {
        using var consumer = Consumer("test");
        try
        {
            return consumer.QueryWatermarkOffsets(new TopicPartition(topic, 0), TimeSpan.FromSeconds(10)).High.Value;
        }
        catch (KafkaException)
        {
            return -1; // the topic doesn't exist yet
        }
    }

    private List<Message<Ignore, string>> ReadDeadLetters(int count)
    {
        using var consumer = Consumer("test");
        consumer.Assign(new TopicPartitionOffset(CardEventsConsumer.DeadLetterTopic, 0, Offset.Beginning));
        return Enumerable.Range(0, count).Select(_ => consumer.Consume(TimeSpan.FromSeconds(10)).Message).ToList();
    }

    private IConsumer<Ignore, string> Consumer(string group) =>
        new ConsumerBuilder<Ignore, string>(new ConsumerConfig { BootstrapServers = Servers, GroupId = group }).Build();

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(60); !condition(); await Task.Delay(200))
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting.");
    }
}
