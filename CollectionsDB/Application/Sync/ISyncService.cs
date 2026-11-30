using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;

namespace CollectionsDB.Application.Sync;

/// <summary>One page of changes. <c>Version</c> is the watermark the client sends as the next <c>since</c>.</summary>
public sealed record Changes(
    long Version,
    bool HasMore,
    bool Reset,
    List<Collection> Collections,
    List<Card> Cards,
    List<Tombstone> Deleted);

public interface ISyncService
{
    /// <summary><paramref name="since"/> = 0 is a reset: the current version and all collections, no cards.</summary>
    Task<Changes> GetChangesAsync(long since, int limit);
}
