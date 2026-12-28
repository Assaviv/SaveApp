using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using CollectionsDB.Configuration;
using CollectionsDB.Services.Events;
using CollectionsService.IntegrationTests.Support;
using DotNetCore.CAP.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Api;

/// <summary>
/// The outbox metrics with real CAP and an unreachable Kafka (ApiFactory: 1 s send timeout, 2 tries):
/// every send fails, so the event gives up after its in-process tries.
/// </summary>
[Collection(PostgresCollection.Name)]
public class EventMetricsTests(PostgresFixture fixture)
{
    [Fact]
    public async Task AnUnsendableEvent_CountsSendErrors_ThenGivesUp_AndShowsAsFailed()
    {
        var measurements = new ConcurrentBag<(string Name, double Value, string? Error)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == EventMetrics.MeterName) l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((i, v, tags, _) => measurements.Add((i.Name, v, ErrorTag(tags))));
        listener.SetMeasurementEventCallback<double>((i, v, tags, _) => measurements.Add((i.Name, v, ErrorTag(tags))));
        listener.Start();

        var client = fixture.Api.ClientFor(Data.NewUser());
        (await client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = Data.NewId(), Title = "Pets", Description = "", Emoji = "🐶" }, ApiFactory.Json))
            .EnsureSuccessStatusCode();

        // Two tries of ~1 s each; the gauges refresh every 10 s.
        double failed = 0;
        for (var i = 0; i < 30 && (failed == 0 || !measurements.Any(m => m.Name == "collections.events.gave_up")); i++)
        {
            await Task.Delay(1000);
            listener.RecordObservableInstruments();
            failed = measurements.Where(m => m.Name == "collections.events.failed").Select(m => m.Value).DefaultIfEmpty().Max();
        }

        Assert.Contains(measurements, m => m.Name == "collections.events.send_errors" && m.Error is not null);
        Assert.Contains(measurements, m => m.Name == "collections.events.gave_up");
        Assert.True(failed >= 1, "the failed gauge counts the event that gave up");
        Assert.DoesNotContain(measurements, m => m.Name == "collections.events.sent");
    }

    [Fact]
    public async Task GaveUp_CountsAnEventOnce_UntilItIsRequeued()
    {
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        // No row reaches this many retries, so the refresh sees no Failed event, as after a requeue.
        using var metrics = new EventMetrics(services.GetRequiredService<IMeterFactory>(),
            Options.Create(new CollectionsDBSettings { ConnectionString = fixture.ServiceConnectionString }),
            Options.Create(new EventsOptions { RetryCount = 1_000_000 }), NullLogger<EventMetrics>.Instance);
        fixture.Api.CreateClient();                                        // CAP's tables exist once the host started
        long count = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == "collections.events.gave_up" && instrument.Meter.Scope == services.GetRequiredService<IMeterFactory>())
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, v, _, _) => Interlocked.Add(ref count, v));
        listener.Start();
        FailedInfo Failed(string id) => new()
        {
            ServiceProvider = services, MessageType = MessageType.Publish,
            Message = new Message(new Dictionary<string, string?> { [Headers.MessageId] = id, [Headers.MessageName] = "topic" }, null)
        };

        metrics.OnGaveUp(Failed("1"));
        metrics.OnGaveUp(Failed("1"));                                     // an overlapping retry pass
        metrics.OnGaveUp(Failed("2"));
        Assert.Equal(2, count);

        await metrics.RefreshAsync(CancellationToken.None);
        metrics.OnGaveUp(Failed("1"));                                     // requeued, and gave up again
        Assert.Equal(3, count);
    }

    private static string? ErrorTag(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        foreach (var tag in tags) if (tag.Key == "error") return tag.Value?.ToString();
        return null;
    }
}
