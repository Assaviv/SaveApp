using SaveApp.Search.Events;

namespace SaveApp.Search.Tests;

public class BackoffTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(1000, 20)] // capped, so that the jitter ends at 30 s
    public void Doubles_AndStaysInTheJitterRange(int attempt, double seconds)
    {
        var delays = Enumerable.Range(0, 1000).Select(_ => CardEventsConsumer.Backoff(attempt).TotalSeconds).ToList();

        Assert.All(delays, d => Assert.InRange(d, seconds * 0.5, seconds * 1.5));
        Assert.True(delays.Distinct().Count() > 1);
    }
}
