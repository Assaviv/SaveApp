using Microsoft.Extensions.Options;

namespace SaveApp.Search.Persistence;

/// <summary>Deletes tombstones older than <see cref="SearchOptions.TombstoneRetentionDays"/> at startup and then daily.</summary>
public sealed class TombstonePurgeService(
    IServiceScopeFactory scopeFactory,
    IOptions<SearchOptions> options,
    ILogger<TombstonePurgeService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var days = options.Value.TombstoneRetentionDays;
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var purged = await scope.ServiceProvider.GetRequiredService<SearchDbContext>().PurgeTombstonesAsync(days, stoppingToken);
                logger.LogInformation("Tombstone purge: {Purged} rows older than {Days} days deleted", purged, days);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Tombstone purge failed; retrying at the next interval");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
