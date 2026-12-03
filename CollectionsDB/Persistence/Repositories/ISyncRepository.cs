using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;

namespace CollectionsDB.Persistence.Repositories;

/// <summary>Rows read from one snapshot. Collections carry no cards. <c>Reset</c>: every collection, no cards or tombstones.</summary>
public sealed record ChangeRows(
    long CurrentVersion,
    bool Reset,
    List<Collection> Collections,
    List<Card> Cards,
    List<Tombstone> Tombstones);

public interface ISyncRepository
{
    /// <summary>
    /// The user's current counter plus up to <paramref name="limit"/> + 1 rows per table with version &gt; <paramref name="since"/>,
    /// ordered by version. <paramref name="since"/> = 0, or one below the user's purged tombstones, is a reset:
    /// every collection and no cards or tombstones.
    /// </summary>
    Task<ChangeRows> GetChangesAsync(long since, int limit);

    /// <summary>
    /// System job, all users: deletes tombstones older than <paramref name="retentionDays"/> and raises each
    /// affected user's <c>purged_before</c> to the highest version deleted. Returns the number of tombstones deleted.
    /// </summary>
    Task<int> PurgeTombstonesAsync(int retentionDays, CancellationToken cancellationToken);
}
