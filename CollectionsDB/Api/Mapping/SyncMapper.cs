using CollectionsDB.Api.Contracts;
using CollectionsDB.Application.Sync;
using CollectionsDB.Domain.Sync;

namespace CollectionsDB.Api.Mapping;

public static class SyncMapper
{
    public static ChangesResponse ToResponse(this Changes changes) => new()
    {
        Version = changes.Version,
        HasMore = changes.HasMore,
        Reset = changes.Reset,
        Collections = changes.Collections.Select(CollectionMapper.ToMetadataResponse).ToList(),
        Cards = changes.Cards.Select(CollectionMapper.ToResponse).ToList(),
        Deleted = changes.Deleted.Select(ToResponse).ToList()
    };

    // The table stores the kind in lower case ("card", "collection").
    public static DeletedResponse ToResponse(this Tombstone tombstone) => new()
    {
        Kind = Enum.Parse<TombstoneKind>(tombstone.Kind, ignoreCase: true),
        Id = tombstone.EntityId,
        CollectionId = tombstone.CollectionId,
        Version = tombstone.Version
    };
}
