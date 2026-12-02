using CollectionsDB.Application.Collections;
using CollectionsDB.Persistence.Repositories;

namespace CollectionsDB.Application.Sync;

public sealed class SyncService(ISyncRepository repository, ICollectionsService collectionsService) : ISyncService
{
    public async Task<Changes> GetChangesAsync(long since, int limit)
    {
        // Before the snapshot starts, so a new user's inbox is in it.
        await collectionsService.EnsureInboxAsync();

        var rows = await repository.GetChangesAsync(since, limit);
        if (since == 0)
        {
            return new Changes(rows.CurrentVersion, false, true, rows.Collections, [], []);
        }

        // All three tables draw from one counter, so versions are unique across them.
        var versions = rows.Collections.Select(c => c.Version)
            .Concat(rows.Cards.Select(c => c.Version))
            .Concat(rows.Tombstones.Select(t => t.Version))
            .Order()
            .Take(limit + 1)
            .ToList();

        var hasMore = versions.Count > limit;
        var version = versions.Count == 0 ? rows.CurrentVersion : versions[Math.Min(limit, versions.Count) - 1];

        return new Changes(
            version,
            hasMore,
            false,
            rows.Collections.Where(c => c.Version <= version).ToList(),
            rows.Cards.Where(c => c.Version <= version).ToList(),
            rows.Tombstones.Where(t => t.Version <= version).ToList());
    }
}
