namespace CollectionsDB.Api.Contracts.Collections;

// Metadata only: cards are created one by one through POST api/Collections/{id}/Cards.
public sealed record CreateCollectionRequest(
    string Id,
    string Title,
    string Description,
    string Emoji);
