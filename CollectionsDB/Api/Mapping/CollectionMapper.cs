using System.Text.Json;
using CollectionsDB.Api.Contracts;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CardType = CollectionsDB.Domain.Cards.CardType;
using CollectionKind = CollectionsDB.Domain.Collections.CollectionKind;

namespace CollectionsDB.Api.Mapping;

// Enums cross between the wire and the domain by name, so their order doesn't matter.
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
        CardType = Enum.Parse<CardType>(request.CardType.ToString()),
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
        Kind = collection.Kind.ToContract(),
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
        Kind = collection.Kind.ToContract(),
        Version = collection.Version,
        Ordinal = collection.Ordinal
    };

    public static CardResponse ToResponse(this Card card) => new()
    {
        Id = card.Id,
        CollectionId = card.CollectionId,
        Key = card.Key,
        Value = card.Value!, // null (no value) is valid: the generated type is just object
        CardType = card.CardType.ToContract(),
        IsFavorite = card.IsFavorite,
        IsArchived = card.IsArchived,
        Rank = card.Rank,
        Version = card.Version
    };

    private static Contracts.CardType ToContract(this CardType type) => Enum.Parse<Contracts.CardType>(type.ToString());

    private static Contracts.CollectionKind ToContract(this CollectionKind kind) =>
        Enum.Parse<Contracts.CollectionKind>(kind.ToString());
}
