using CollectionsDB.Persistence.Repositories;

namespace CollectionsDB.Services.Sync;

/// <summary>
/// Deletes tombstones older than <c>Sync:TombstoneRetentionDays</c>, shortly after startup and then every
/// <c>Sync:TombstonePurgeInterval</c>. A client whose watermark is below the purged versions gets a reset.
/// </summary>
public sealed class TombstonePurgeService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<TombstonePurgeService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retentionDays = configuration.GetValue("Sync:TombstoneRetentionDays", 90);
        using var timer = new PeriodicTimer(configuration.GetValue("Sync:TombstonePurgeInterval", TimeSpan.FromDays(1)));

        // Short delay so the first run doesn't compete with startup (migrations, warm-up).
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var purged = await scope.ServiceProvider.GetRequiredService<ISyncRepository>()
                    .PurgeTombstonesAsync(retentionDays, stoppingToken);
                logger.LogInformation("Tombstone purge: {Purged} rows older than {Days} days deleted", purged, retentionDays);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Tombstone purge failed; retrying at the next interval");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
