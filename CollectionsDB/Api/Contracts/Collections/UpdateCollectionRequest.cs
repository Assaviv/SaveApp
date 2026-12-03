namespace CollectionsDB.Api.Contracts.Collections;

// Metadata only: the id comes from the route, and cards change through the …/Cards endpoints.
public sealed record UpdateCollectionRequest(
    string Title,
    string Description,
    string Emoji);
