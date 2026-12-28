using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace CollectionsDB.Services.Events;

/// <summary>Settings of the event outbox (CAP), bound from the <c>Events</c> config section.</summary>
public sealed class EventsOptions
{
    public const string Section = "Events";

    [Required]
    public string Topic { get; set; } = "collections.events.v1";

    [Range(1, 100)]
    public int Partitions { get; set; } = 3;

    /// <summary>
    /// The largest event, set on the producer and on the topic. The API's body limit is 30 MB (Kestrel's default) and JSON
    /// escaping at most triples text (emoji), so no text is ever too big. Must stay under the broker's
    /// socket.request.max.bytes (default 104,857,600). Raise it with the API's body limit.
    /// </summary>
    [Range(1_000_000, 100_000_000)]
    public int MaxMessageBytes { get; set; } = 100_000_000;

    /// <summary>How long one send may wait for Kafka's ack (librdkafka's message.timeout.ms; its default is 300 s).</summary>
    [Range(1, 300)]
    public int SendTimeoutSeconds { get; set; } = 30;

    /// <summary>CAP's FailedRetryInterval: seconds between background retries of an unsent event.</summary>
    [Range(1, 3600)]
    public int RetryIntervalSeconds { get; set; } = 60;

    /// <summary>
    /// CAP's FailedRetryCount. CAP retries every failure alike, so this only has to cover Kafka outages:
    /// 1440 × 60 s ≈ one day heals itself. After that an event stays Failed until requeued.
    /// </summary>
    [Range(1, 1_000_000)]
    public int RetryCount { get; set; } = 1440;

    /// <summary>How long a Failed event is kept for a requeue (CAP deletes it after this). 90 days.</summary>
    [Range(3600, int.MaxValue)]
    public int FailedExpirySeconds { get; set; } = 90 * 24 * 3600;
}

[OptionsValidator]
public sealed partial class EventsOptionsValidator : IValidateOptions<EventsOptions>;
