namespace CollectionsDB.Api.Contracts.Sync;

/// <summary><c>Kind</c> is "card" or "collection"; <c>CollectionId</c> is set for cards only.</summary>
public sealed record DeletedResponse(string Kind, string Id, string? CollectionId, long Version);
