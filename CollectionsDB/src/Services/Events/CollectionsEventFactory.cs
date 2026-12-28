using CollectionsDB.Api.Mapping;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;
using SaveApp.Contracts;

namespace CollectionsDB.Services.Events;

/// <summary>
/// Builds the <see cref="CollectionsEvent"/> for a saved card or collection, or a tombstone. The entity has the
/// API's shape (the same mappers), minus base64 media. Text is never shortened: consumers such as search need all
/// of it. The API's limit (<see cref="CardText.MaxLength"/>) keeps the event under Kafka's 1 MB.
/// </summary>
public static class CollectionsEventFactory
{
    /// <summary>A rank is an order key, not text (normally a few chars), so an absurd one is cut.</summary>
    public const int MaxRankChars = 1000;

    public static CollectionsEvent ForCollection(CollectionsEventType type, Collection collection, string userId)
    {
        return New(type, userId, collection.Version, collection.UpdatedAt, omitted: false, collection: collection.ToMetadataResponse());
    }

    public static CollectionsEvent ForCard(CollectionsEventType type, Card card, string userId)
    {
        var response = card.ToResponse();
        response.Value = CardText.WithoutMedia(card.CardType, card.Value, out var omitted)!;
        response.Rank = CutRank(response.Rank, ref omitted);
        return New(type, userId, card.Version, card.UpdatedAt, omitted, card: response);
    }

    public static CollectionsEvent ForDeleted(Tombstone tombstone, string userId) =>
        New(tombstone.Kind == "card" ? CollectionsEventType.CARD_DELETED : CollectionsEventType.COLLECTION_DELETED,
            userId, tombstone.Version, new DateTimeOffset(DateTime.SpecifyKind(tombstone.DeletedAt, DateTimeKind.Utc)),
            omitted: false, deleted: tombstone.ToResponse());

    private static CollectionsEvent New(CollectionsEventType type, string userId, long version, DateTimeOffset occurredAt,
        bool omitted, CollectionMetadataResponse? collection = null, CardResponse? card = null, DeletedResponse? deleted = null) => new()
    {
        EventId = Guid.NewGuid(),
        Type = type,
        UserId = userId,
        Version = version,
        OccurredAt = occurredAt,
        Collection = collection,
        Card = card,
        Deleted = deleted,
        ValueOmitted = omitted ? true : null
    };

    private static string CutRank(string rank, ref bool omitted)
    {
        if (rank is null || rank.Length <= MaxRankChars) return rank!;
        omitted = true;
        return rank[..MaxRankChars];
    }
}
