using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;

namespace CollectionsDB.Persistence.Repositories;

/// <summary>Rows read from one snapshot. Collections carry no cards.</summary>
public sealed record ChangeRows(
    long CurrentVersion,
    List<Collection> Collections,
    List<Card> Cards,
    List<Tombstone> Tombstones);

public interface ISyncRepository
{
    /// <summary>
    /// The user's current counter plus up to <paramref name="limit"/> + 1 rows per table with version &gt; <paramref name="since"/>,
    /// ordered by version. <paramref name="since"/> = 0 returns every collection and no cards or tombstones.
    /// </summary>
    Task<ChangeRows> GetChangesAsync(long since, int limit);
}
