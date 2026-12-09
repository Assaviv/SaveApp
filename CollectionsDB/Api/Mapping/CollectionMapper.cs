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
        Emoji = request.Emoji
    };

    public static Card ToDomain(this CardRequest request) => new()
    {
        Id = request.Id ?? "",
        Key = request.Key,
        Value = request.Value as JsonElement?,
        CardType = request.CardType,
        IsFavorite = request.IsFavorite ?? false,
        IsArchived = request.IsArchived ?? false,
        Rank = request.Rank ?? ""
    };

    public static CollectionResponse ToResponse(this Collection collection) => new()
    {
        Id = collection.Id,
        Title = collection.Title,
        Description = collection.Description,
        Emoji = collection.Emoji,
        Kind = collection.Kind,
        Cards = collection.Cards.Select(ToResponse).ToList(),
        Version = collection.Version,
        Ordinal = collection.Ordinal
    };

    public static CollectionMetadataResponse ToMetadataResponse(this Collection collection) => new()
    {
        Id = collection.Id,
        Title = collection.Title,
        Description = collection.Description,
        Emoji = collection.Emoji,
        Kind = collection.Kind,
        Version = collection.Version,
        Ordinal = collection.Ordinal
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
        Version = card.Version
    };
}
