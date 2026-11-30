using CollectionsDB.Api.Contracts.Cards;
using CollectionsDB.Api.Contracts.Collections;

namespace CollectionsDB.Api.Contracts.Sync;

/// <summary>Collections are metadata only: their <c>Cards</c> list is always empty.</summary>
public sealed record ChangesResponse(
    long Version,
    bool HasMore,
    bool Reset,
    List<CollectionResponse> Collections,
    List<CardResponse> Cards,
    List<DeletedResponse> Deleted);
