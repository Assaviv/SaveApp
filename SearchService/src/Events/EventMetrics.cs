using System.Diagnostics.Metrics;
using DotNetCore.CAP.Messages;

namespace SaveApp.Search.Events;

/// <summary>The <c>SearchService.Events</c> meter: events that used up their retries.</summary>
public sealed class EventMetrics(IMeterFactory meters, ILogger<EventMetrics> logger)
{
    public const string MeterName = "SearchService.Events";

    private readonly Counter<long> _gaveUp = meters.Create(MeterName).CreateCounter<long>("search.events.gave_up",
        description: "Events that used up their retries and are now Failed in search.received (need a requeue).");

    /// <summary>CAP's FailedThresholdCallback.</summary>
    public void OnGaveUp(FailedInfo failed)
    {
        _gaveUp.Add(1);
        logger.LogError(
            "Event {MessageId} ({Name}) stopped retrying and is Failed. Fix the cause, then requeue it: " +
            "UPDATE search.received SET \"Retries\" = 0 WHERE \"StatusName\" = 'Failed';",
            failed.Message.GetId(), failed.Message.GetName());
    }
}
