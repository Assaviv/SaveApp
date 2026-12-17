using SaveApp.Contracts;

namespace SaveApp.Analytics.Persistence;

public sealed record CollectionRow(string Id, string Title, string Emoji, long Ordinal);

/// <summary>A collection's cards that are not archived: how many, how many changed since the "recent" cutoff, and the last change.</summary>
public sealed record CollectionCardStats(string CollectionId, int Cards, int Recent, DateTimeOffset LastChangedAt);

public sealed record TypeCount(CardType CardType, int Count);

public sealed record ChecklistRow(string CollectionId, int Done, int Total);

/// <summary>
/// One (field, spelling, value) group of KEY_VALUE/STORY cards whose trimmed, lower-cased key (<c>Norm</c>) is on 3+ cards.
/// <c>Number</c> is set when the value is a number; <c>Text</c> is the value cut to 100 characters, <c>Long</c> when it was longer.
/// </summary>
public sealed record FieldValueRow(string Norm, string Spelling, double? Number, string? Text, bool Long, int Count);

/// <summary>Raw aggregates for one scope (all collections, or one). Archived cards count only in <c>Archived</c>.</summary>
public sealed record AnalyticsRows(
    int Cards,
    int Favorites,
    int Archived,
    List<TypeCount> ByType,
    List<CollectionRow> Collections,
    List<CollectionCardStats> PerCollection,
    List<DateTimeOffset> CreatedSince,
    List<ChecklistRow> Checklists,
    List<FieldValueRow> FieldValues);

public interface IAnalyticsRepository
{
    /// <summary>Whether the user has a collection with this id.</summary>
    Task<bool> CollectionExistsAsync(string collectionId);

    /// <summary>
    /// The user's aggregates, all read in one snapshot. <paramref name="collectionId"/> null = all collections.
    /// <c>CreatedSince</c> holds the creation times at or after <paramref name="createdSince"/>; <c>Recent</c> counts
    /// cards changed at or after <paramref name="recentSince"/>. <c>Collections</c> is always every collection.
    /// </summary>
    Task<AnalyticsRows> GetRowsAsync(string? collectionId, DateTimeOffset createdSince, DateTimeOffset recentSince);
}
