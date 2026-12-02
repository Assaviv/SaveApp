using CollectionsDB.Api.Contracts.Cards;
using CollectionsDB.Api.Contracts.Collections;

namespace CollectionsDB.Api.Contracts.Sync;

/// <summary>Changed cards come in the flat <c>Cards</c> list, each with its <c>CollectionId</c>, not inside their collections.</summary>
public sealed record ChangesResponse(
    long Version,
    bool HasMore,
    bool Reset,
    List<CollectionMetadataResponse> Collections,
    List<CardResponse> Cards,
    List<DeletedResponse> Deleted);
