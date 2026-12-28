using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using CollectionsDB.Configuration;
using Confluent.Kafka;
using DotNetCore.CAP;
using DotNetCore.CAP.Diagnostics;
using DotNetCore.CAP.Messages;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CollectionsDB.Services.Events;

/// <summary>
/// Outbox metrics on the <c>CollectionsService.Events</c> meter (the Aspire dashboard shows them):
/// counters from CAP's diagnostic events (one per send attempt) and gauges read from collections.published
/// every 10 s. CAP itself only counts throughput.
/// </summary>
public sealed class EventMetrics : BackgroundService, IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
{
    public const string MeterName = "CollectionsService.Events";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);

    private readonly Counter<long> _sent;
    private readonly Counter<long> _sendErrors;
    private readonly Counter<long> _gaveUp;
    private readonly Histogram<double> _sendDuration;
    private readonly string _connectionString;
    private readonly int _retryCount;
    private readonly ILogger<EventMetrics> _logger;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly ConcurrentDictionary<string, bool> _givenUp = new(); // message ids already counted
    private volatile Snapshot _snapshot = new(0, 0, 0);

    private sealed record Snapshot(long Pending, long Failed, double OldestPendingSeconds);

    public EventMetrics(IMeterFactory meters, IOptions<CollectionsDBSettings> db, IOptions<EventsOptions> events,
        ILogger<EventMetrics> logger)
    {
        _connectionString = db.Value.ConnectionString;
        _retryCount = events.Value.RetryCount;
        _logger = logger;
        var meter = meters.Create(MeterName);
        _sent = meter.CreateCounter<long>("collections.events.sent", description: "Events Kafka acknowledged.");
        _sendErrors = meter.CreateCounter<long>("collections.events.send_errors",
            description: "Failed send attempts, tagged with the Kafka error code (or exception type).");
        _gaveUp = meter.CreateCounter<long>("collections.events.gave_up",
            description: "Events that used up their retries and are now Failed (need a requeue).");
        _sendDuration = meter.CreateHistogram<double>("collections.events.send_duration", unit: "ms",
            description: "Time from CAP's send to Kafka's acknowledgement.");
        meter.CreateObservableGauge("collections.events.pending", () => _snapshot.Pending,
            description: "Stored events not sent yet (waiting or retrying).");
        meter.CreateObservableGauge("collections.events.failed", () => _snapshot.Failed,
            description: "Events that stopped retrying. Above 0: requeue them once the cause is fixed.");
        meter.CreateObservableGauge("collections.events.oldest_pending_age", () => _snapshot.OldestPendingSeconds, unit: "s",
            description: "Age of the oldest unsent event: how far consumers lag behind.");
    }

    /// <summary>
    /// CAP's FailedThresholdCallback: an event used up its retries. CAP's retry passes can overlap and call this more
    /// than once for one event, so each is counted once until no event is Failed any more (a requeue).
    /// </summary>
    public void OnGaveUp(FailedInfo failed)
    {
        if (!_givenUp.TryAdd(failed.Message.GetId(), true)) return;
        _gaveUp.Add(1);
        _logger.LogError(
            "Event {MessageId} ({Name}) stopped retrying and is Failed. Fix the cause, then requeue it: " +
            "UPDATE collections.published SET \"Retries\" = 0 WHERE \"StatusName\" = 'Failed';",
            failed.Message.GetId(), failed.Message.GetName());
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var subscription = DiagnosticListener.AllListeners.Subscribe(this);
        while (!stoppingToken.IsCancellationRequested)
        {
            await RefreshAsync(stoppingToken);
            await Task.Delay(RefreshInterval, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
        lock (_subscriptions) _subscriptions.ForEach(s => s.Dispose());
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            // CAP marks a row Failed after every failed attempt and counts them in "Retries"; it retries the row
            // until "Retries" reaches FailedRetryCount. So Failed below that is still pending, not given up.
            await using var command = new NpgsqlCommand("""
                WITH s AS (
                    SELECT "Added", "StatusName" = 'Scheduled' OR ("StatusName" = 'Failed' AND "Retries" < $1) AS pending,
                           "StatusName" = 'Failed' AND "Retries" >= $1 AS failed
                    FROM collections.published)
                SELECT count(*) FILTER (WHERE pending), count(*) FILTER (WHERE failed), min("Added") FILTER (WHERE pending)
                FROM s
                """, connection);
            command.Parameters.Add(new NpgsqlParameter { Value = _retryCount });
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            // CAP writes "Added" as the app's local time (DateTime.Now).
            var oldest = reader.IsDBNull(2) ? 0 : Math.Max(0, (DateTime.Now - reader.GetDateTime(2)).TotalSeconds);
            _snapshot = new Snapshot(reader.GetInt64(0), reader.GetInt64(1), oldest);
            if (_snapshot.Failed == 0) _givenUp.Clear();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // CAP creates its tables at startup; nothing to count yet.
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "Could not read the outbox metrics");
        }
    }

    void IObserver<DiagnosticListener>.OnNext(DiagnosticListener listener)
    {
        if (listener.Name != CapDiagnosticListenerNames.DiagnosticListenerName) return;
        lock (_subscriptions) _subscriptions.Add(listener.Subscribe(this));
    }

    void IObserver<KeyValuePair<string, object?>>.OnNext(KeyValuePair<string, object?> e)
    {
        if (e.Value is not CapEventDataPubSend data) return;
        switch (e.Key)
        {
            case CapDiagnosticListenerNames.AfterPublish:
                _sent.Add(1);
                if (data.ElapsedTimeMs is { } ms) _sendDuration.Record(ms);
                break;
            case CapDiagnosticListenerNames.ErrorPublish:
                _sendErrors.Add(1, new KeyValuePair<string, object?>("error", ErrorName(data.Exception)));
                break;
        }
    }

    // The Kafka error code when there is one (MsgSizeTooLarge, Local_MsgTimedOut, ...), else the exception type.
    private static string ErrorName(Exception? e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is KafkaException kafka) return kafka.Error.Code.ToString();
        }
        return e?.GetType().Name ?? "unknown";
    }

    void IObserver<DiagnosticListener>.OnCompleted() { }
    void IObserver<DiagnosticListener>.OnError(Exception error) { }
    void IObserver<KeyValuePair<string, object?>>.OnCompleted() { }
    void IObserver<KeyValuePair<string, object?>>.OnError(Exception error) { }
}
