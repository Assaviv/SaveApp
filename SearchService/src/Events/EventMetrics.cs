using System.Diagnostics.Metrics;

namespace SaveApp.Search.Events;

/// <summary>The consumer's metrics on the <c>SearchService.Events</c> meter.</summary>
public sealed class EventMetrics
{
    public const string MeterName = "SearchService.Events";

    private long _oldestUnfinished; // Unix ms, 0 when idle

    public EventMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        DeadLettered = meter.CreateCounter<long>("search.events.dead_lettered",
            description: "Events sent to search.events.dlq. Each one needs a developer.");
        meter.CreateObservableGauge("search.events.lag_seconds", LagSeconds, unit: "s",
            description: "Age of the oldest unfinished event, 0 when idle. High: an outage, or the consumer is behind.");
    }

    public Counter<long> DeadLettered { get; }

    public void SetOldestUnfinished(long unixMs) => Volatile.Write(ref _oldestUnfinished, unixMs);

    private double LagSeconds()
    {
        var oldest = Volatile.Read(ref _oldestUnfinished);
        return oldest == 0 ? 0 : Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - oldest) / 1000.0);
    }
}
