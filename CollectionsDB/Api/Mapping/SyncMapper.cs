using CollectionsDB.Api.Contracts.Sync;
using CollectionsDB.Application.Sync;
using CollectionsDB.Domain.Sync;

namespace CollectionsDB.Api.Mapping;

public static class SyncMapper
{
    // Collections are loaded without their cards, so CollectionMapper gives metadata-only responses.
    public static ChangesResponse ToResponse(this Changes changes) => new(
        changes.Version,
        changes.HasMore,
        changes.Reset,
        changes.Collections.Select(CollectionMapper.ToResponse).ToList(),
        changes.Cards.Select(CollectionMapper.ToResponse).ToList(),
        changes.Deleted.Select(ToResponse).ToList());

    public static DeletedResponse ToResponse(this Tombstone tombstone) =>
        new(tombstone.Kind, tombstone.EntityId, tombstone.CollectionId, tombstone.Version);
}
