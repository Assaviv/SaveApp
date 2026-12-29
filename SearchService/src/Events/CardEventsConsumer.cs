using System.Net;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.EntityFrameworkCore;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Persistence;

namespace SaveApp.Search.Events;

/// <summary>
/// Reads CollectionsService's events and applies them, one at a time. When one fails, a check decides: the embedder or
/// Postgres is down (stop consuming until it is back), or only this event is bad (retry it later, then dead-letter it).
/// </summary>
public sealed class CardEventsConsumer(
    IConfiguration configuration, IServiceScopeFactory scopes, EventMetrics metrics, ILogger<CardEventsConsumer> logger)
    : BackgroundService
{
    public const string Topic = "collections.events.v1";
    public const string DeadLetterTopic = "search.events.dlq";
    public const string Group = "search";
    private const int MaxRetries = 3;

    private sealed class PendingEvent(ConsumeResult<byte[], byte[]> message)
    {
        public ConsumeResult<byte[], byte[]> Message => message;
        public int Retries { get; set; }
        public DateTime Due { get; set; } = DateTime.UtcNow;
    }

    // Consumed but unfinished events: the current one and those waiting for a retry. They hold back the commit.
    private readonly List<PendingEvent> _pending = [];
    private readonly Dictionary<TopicPartition, long> _next = [];      // offset after the last consumed event
    private readonly Dictionary<TopicPartition, long> _committed = [];

    private bool _paused;   // the partitions are paused in Kafka's client
    private bool _down;     // outage: apply nothing until the check passes
    private int _downCount; // failed checks in a row, for the backoff
    private DateTime _nextCheck;

    /// <summary>1, 2, 4 … s with jitter (× 0.5 to 1.5), at most 30 s.</summary>
    internal static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempt), 20) * (0.5 + Random.Shared.NextDouble()));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await ConsumeAsync(stoppingToken);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // Kafka is down, the topic doesn't exist yet, or a bug: start again from the committed offsets.
                logger.LogError(e, "The event consumer failed; it restarts in 5 s");
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task ConsumeAsync(CancellationToken ct)
    {
        _pending.Clear();
        _next.Clear();
        _committed.Clear();

        var servers = configuration.GetConnectionString("kafka");
        await CreateDeadLetterTopicAsync(servers);
        using var producer = new ProducerBuilder<byte[], byte[]>(
            new ProducerConfig { BootstrapServers = servers, Acks = Acks.All, MessageTimeoutMs = 10_000 }).Build();
        using var consumer = new ConsumerBuilder<byte[], byte[]>(new ConsumerConfig
            {
                BootstrapServers = servers,
                GroupId = Group,
                AutoOffsetReset = AutoOffsetReset.Earliest,
                EnableAutoCommit = false
            })
            // Also called for lost partitions. Their new owner reads the unfinished events again.
            .SetPartitionsRevokedHandler((_, lost) => lost.ForEach(p => Forget(p.TopicPartition)))
            .Build();
        try
        {
            consumer.Subscribe(Topic);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Poll(consumer);

                if (_down && DateTime.UtcNow >= _nextCheck)
                {
                    if (await IsHealthyAsync(ct))
                    {
                        _down = false;
                        logger.LogInformation("The embedder and Postgres answer again; consuming goes on");
                    }
                    else
                    {
                        StopUntilNextCheck();
                    }
                }
                if (!_down && NextDue() is { } next && await HandleAsync(next, producer, ct))
                {
                    _pending.Remove(next);
                }

                Commit(consumer);
                metrics.SetOldestUnfinished(_pending.Select(p => p.Message.Message.Timestamp.UnixTimestampMs).DefaultIfEmpty(0).Min());
            }
        }
        finally
        {
            consumer.Close(); // leave the group now, so another instance takes over at once
        }
    }

    private PendingEvent? NextDue() => _pending.Where(p => p.Due <= DateTime.UtcNow).MinBy(p => p.Due);

    /// <summary>Takes the next event, unless one is due already. Polls even then: Kafka drops a consumer that doesn't.</summary>
    private void Poll(IConsumer<byte[], byte[]> consumer)
    {
        if (_down || NextDue() is not null)
        {
            consumer.Pause(consumer.Assignment); // every time: a rebalance may have added a partition
            _paused = true;
        }
        else if (_paused)
        {
            consumer.Resume(consumer.Assignment);
            _paused = false;
        }

        var message = consumer.Consume(TimeSpan.FromMilliseconds(_down || !_paused ? 200 : 0));
        if (message is null) return;
        _pending.Add(new PendingEvent(message));
        _committed.TryAdd(message.TopicPartition, message.Offset);
        _next[message.TopicPartition] = message.Offset + 1;
        metrics.SetOldestUnfinished(_pending.Min(p => p.Message.Message.Timestamp.UnixTimestampMs));
    }

    /// <summary>True when the event is finished: applied, or safely in the dead-letter topic.</summary>
    private async Task<bool> HandleAsync(PendingEvent pending, IProducer<byte[], byte[]> producer, CancellationToken ct)
    {
        JsonDocument json;
        try
        {
            json = JsonDocument.Parse(pending.Message.Message.Value);
        }
        catch (JsonException e)
        {
            return await DeadLetterAsync(pending.Message, e, producer, ct);
        }

        Exception error;
        try
        {
            using var _ = json;
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CardEmbedder>().ApplyAsync(json.RootElement, ct);
            _downCount = 0;
            return true;
        }
        // Not "is not OperationCanceledException": an HttpClient timeout is one too.
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            error = e;
        }

        if (!await IsHealthyAsync(ct))
        {
            logger.LogWarning(error, "The embedder or Postgres is down; consuming stops until it is back");
            StopUntilNextCheck();
            return false;
        }

        var rejected = error is HttpRequestException { StatusCode: HttpStatusCode.BadRequest };
        if (!rejected && pending.Retries < MaxRetries)
        {
            _downCount = 0;
            pending.Due = DateTime.UtcNow + Backoff(pending.Retries++);
            logger.LogWarning(error, "Event {Offset} failed; retry {Retry} of {MaxRetries} follows",
                pending.Message.TopicPartitionOffset, pending.Retries, MaxRetries);
            return false;
        }

        return await DeadLetterAsync(pending.Message, error, producer, ct);
    }

    private async Task<bool> DeadLetterAsync(
        ConsumeResult<byte[], byte[]> message, Exception error, IProducer<byte[], byte[]> producer, CancellationToken ct)
    {
        var headers = new Headers();
        foreach (var header in message.Message.Headers.Where(h => h.Key != "error")) headers.Add(header.Key, header.GetValueBytes());
        headers.Add("error", Encoding.UTF8.GetBytes($"{error.GetType().Name}: {error.Message}"));
        try
        {
            await producer.ProduceAsync(DeadLetterTopic,
                new Message<byte[], byte[]> { Key = message.Message.Key, Value = message.Message.Value, Headers = headers }, ct);
        }
        catch (KafkaException e)
        {
            logger.LogError(e, "Could not write event {Offset} to {Topic}; it is tried again", message.TopicPartitionOffset, DeadLetterTopic);
            StopUntilNextCheck();
            return false;
        }
        _downCount = 0;
        metrics.DeadLettered.Add(1);
        logger.LogError(error, "Event {Offset} went to {Topic}. Fix the cause, then send it to {Source} again",
            message.TopicPartitionOffset, DeadLetterTopic, Topic);
        return true;
    }

    private void StopUntilNextCheck()
    {
        _down = true;
        _nextCheck = DateTime.UtcNow + Backoff(_downCount++);
    }

    /// <summary>Tells an outage from a bad event: can a short text be embedded, and does Postgres answer?</summary>
    private async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            EmbeddingService.ToVector(await scope.ServiceProvider.GetRequiredService<EmbeddingService>()
                .GetDocumentEmbeddingAsync("health check", ct));
            await scope.ServiceProvider.GetRequiredService<SearchDbContext>().Database.ExecuteSqlAsync($"SELECT 1", ct);
            return true;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Check failed: {Error}", e.Message);
            return false;
        }
    }

    /// <summary>Commits each partition up to its oldest unfinished event.</summary>
    private void Commit(IConsumer<byte[], byte[]> consumer)
    {
        foreach (var (partition, next) in _next)
        {
            var offset = _pending.Where(p => p.Message.TopicPartition == partition)
                .Select(p => p.Message.Offset.Value).DefaultIfEmpty(next).Min();
            if (offset == _committed[partition]) continue;
            try
            {
                consumer.Commit([new TopicPartitionOffset(partition, offset)]);
                _committed[partition] = offset;
            }
            catch (KafkaException e)
            {
                logger.LogWarning(e, "Could not commit {Partition}; the next pass tries again", partition);
            }
        }
    }

    private void Forget(TopicPartition partition)
    {
        _pending.RemoveAll(p => p.Message.TopicPartition == partition);
        _next.Remove(partition);
        _committed.Remove(partition);
    }

    private static async Task CreateDeadLetterTopicAsync(string? servers)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = servers }).Build();
        try
        {
            await admin.CreateTopicsAsync(
                [
                    new TopicSpecification
                    {
                        Name = DeadLetterTopic,
                        NumPartitions = 1,
                        ReplicationFactor = -1, // the broker's default
                        Configs = new() { ["retention.ms"] = $"{(long)TimeSpan.FromDays(30).TotalMilliseconds}" }
                    }
                ],
                new CreateTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(10) });
        }
        catch (CreateTopicsException e) when (e.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
        }
    }
}
