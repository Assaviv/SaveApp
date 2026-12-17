using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using CollectionsDB.Services.Events;
using CollectionsService.IntegrationTests.Support;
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

    private static string? ErrorTag(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        foreach (var tag in tags) if (tag.Key == "error") return tag.Value?.ToString();
        return null;
    }
}
