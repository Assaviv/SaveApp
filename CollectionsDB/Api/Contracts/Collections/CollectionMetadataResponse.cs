namespace CollectionsDB.Api.Contracts.Collections;

/// <summary>A collection without its cards, for responses that send cards separately (sync, collection list).</summary>
public sealed record CollectionMetadataResponse(
    string Id,
    string UserId,
    string Title,
    string Description,
    string Emoji,
    string Kind,
    long Version);
