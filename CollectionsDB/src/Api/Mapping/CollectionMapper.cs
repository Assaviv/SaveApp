using System.Text.Json;
using SaveApp.Contracts;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;

namespace CollectionsDB.Api.Mapping;

public static class CollectionMapper
{
    public static Collection ToDomain(this CreateCollectionRequest request) => new()
    {
        Id = request.Id,
        Title = request.Title,
        Description = request.Description,
        Emoji = request.Emoji,
        CreatedAt = ClientCreatedAt(request.CreatedAt)
    };

    public static Card ToDomain(this CardRequest request) => new()
    {
        Id = request.Id ?? "",
        Key = request.Key,
        Value = request.Value as JsonElement?,
        CardType = request.CardType,
        IsFavorite = request.IsFavorite ?? false,
        IsArchived = request.IsArchived ?? false,
        Rank = request.Rank ?? "",
        CreatedAt = ClientCreatedAt(request.CreatedAt)
    };

    // The client's creation time, unless missing or in the future (a wrong device clock): then default,
    // which the DB fills with now(). UTC, since Npgsql writes only offset 0 to timestamptz.
    internal static DateTimeOffset ClientCreatedAt(DateTimeOffset? createdAt) =>
        createdAt is { } t && t <= DateTimeOffset.UtcNow ? t.ToUniversalTime() : default;

    public static CollectionResponse ToResponse(this Collection collection) => new()
    {
        Id = collection.Id,
        Title = collection.Title,
        Description = collection.Description,
        Emoji = collection.Emoji,
        Kind = collection.Kind,
        Cards = collection.Cards.Select(ToResponse).ToList(),
        Version = collection.Version,
        Ordinal = collection.Ordinal,
        CreatedAt = collection.CreatedAt,
        UpdatedAt = collection.UpdatedAt
    };

    public static CollectionMetadataResponse ToMetadataResponse(this Collection collection) => new()
    {
        Id = collection.Id,
        Title = collection.Title,
        Description = collection.Description,
        Emoji = collection.Emoji,
        Kind = collection.Kind,
        Version = collection.Version,
        Ordinal = collection.Ordinal,
        CreatedAt = collection.CreatedAt,
        UpdatedAt = collection.UpdatedAt
    };

    public static CardResponse ToResponse(this Card card) => new()
    {
        Id = card.Id,
        CollectionId = card.CollectionId,
        Key = card.Key,
        Value = card.Value!, // null (no value) is valid: the generated type is just object
        CardType = card.CardType,
        IsFavorite = card.IsFavorite,
        IsArchived = card.IsArchived,
        Rank = card.Rank,
        Version = card.Version,
        CreatedAt = card.CreatedAt,
        UpdatedAt = card.UpdatedAt
    };
}
