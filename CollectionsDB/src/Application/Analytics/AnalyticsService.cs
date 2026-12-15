using CollectionsDB.Persistence.Repositories;
using SaveApp.Contracts;

namespace CollectionsDB.Application.Analytics;

public sealed class AnalyticsService(
    IAnalyticsRepository repository,
    ICollectionsRepository collections,
    TimeProvider time) : IAnalyticsService
{
    internal const int Weeks = 12;
    private const int TopCollections = 5;
    private const int ActiveCollections = 3;
    private const int ActiveDays = 30;
    private const int StaleDays = 90;
    private const int MaxStale = 10;

    internal const int MinFieldCards = 3;
    internal const double NumericShare = 0.8;
    internal const int MaxCategories = 8;
    internal const int MaxFields = 10;
    internal const int Bins = 5;
    internal const int MaxItems = 10;

    public async Task<AnalyticsOverviewResponse?> GetOverviewAsync(string? collectionId)
    {
        if (collectionId is not null && !await collections.CollectionExistsAsync(collectionId))
        {
            return null;
        }

        var now = time.GetUtcNow();
        var firstWeek = StartOfWeek(now).AddDays(-7 * (Weeks - 1));
        var rows = await repository.GetRowsAsync(collectionId, firstWeek, now.AddDays(-ActiveDays));

        var byId = rows.Collections.ToDictionary(c => c.Id);
        var allScope = collectionId is null;

        return new AnalyticsOverviewResponse
        {
            Totals = new AnalyticsTotals
            {
                Cards = rows.Cards,
                Favorites = rows.Favorites,
                Archived = rows.Archived,
                Collections = allScope ? rows.Collections.Count : null,
            },
            ByType = rows.ByType
                .Where(t => t.Count > 0)
                .OrderByDescending(t => t.Count).ThenBy(t => t.CardType.ToString(), StringComparer.Ordinal)
                .Select(t => new CardTypeCount { CardType = t.CardType, Count = t.Count })
                .ToList(),
            TopCollections = allScope
                ? Stats(rows.PerCollection.Where(s => s.Cards > 0)
                    .OrderByDescending(s => s.Cards).ThenBy(s => byId.GetValueOrDefault(s.CollectionId)?.Ordinal ?? long.MaxValue)
                    .Take(TopCollections), byId, s => s.Cards)
                : [],
            Weekly = WeeklyCounts(rows.CreatedSince, firstWeek),
            ActiveCollections = allScope
                ? Stats(rows.PerCollection.Where(s => s.Recent > 0)
                    .OrderByDescending(s => s.Recent).ThenByDescending(s => s.LastChangedAt)
                    .Take(ActiveCollections), byId, s => s.Recent)
                : [],
            StaleCollections = allScope
                ? Stats(rows.PerCollection.Where(s => s.LastChangedAt < now.AddDays(-StaleDays))
                    .OrderBy(s => s.LastChangedAt)
                    .Take(MaxStale), byId, s => s.Cards, withLastChange: true)
                : [],
            Checklists = rows.Checklists
                .Where(c => c.Total > 0 && byId.ContainsKey(c.CollectionId))
                .OrderBy(c => (double)c.Done / c.Total).ThenBy(c => byId[c.CollectionId].Ordinal)
                .Select(c => new ChecklistProgress { CollectionId = c.CollectionId, Title = byId[c.CollectionId].Title, Done = c.Done, Total = c.Total })
                .ToList(),
            Fields = DetectFields(rows.FieldValues),
        };
    }

    private static List<CollectionStat> Stats(
        IEnumerable<CollectionCardStats> stats, Dictionary<string, CollectionRow> byId, Func<CollectionCardStats, int> count, bool withLastChange = false) =>
        stats
            .Where(s => byId.ContainsKey(s.CollectionId))
            .Select(s => new CollectionStat
            {
                Id = s.CollectionId,
                Title = byId[s.CollectionId].Title,
                Emoji = byId[s.CollectionId].Emoji,
                Count = count(s),
                LastChangedAt = withLastChange ? s.LastChangedAt : null,
            })
            .ToList();

    /// <summary>Monday 00:00 UTC of the week holding <paramref name="t"/>.</summary>
    internal static DateTimeOffset StartOfWeek(DateTimeOffset t)
    {
        var day = new DateTimeOffset(t.UtcDateTime.Date, TimeSpan.Zero);
        return day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
    }

    internal static List<WeekCount> WeeklyCounts(IEnumerable<DateTimeOffset> created, DateTimeOffset firstWeek)
    {
        var counts = new int[Weeks];
        foreach (var t in created)
        {
            var week = (int)Math.Floor((t - firstWeek).TotalDays / 7);
            if (week is >= 0 and < Weeks) counts[week]++;
        }

        return counts.Select((count, i) => new WeekCount { WeekStart = firstWeek.AddDays(7 * i), Count = count }).ToList();
    }

    /// <summary>
    /// Groups the value rows into fields (3+ cards; a field is a key prefix, the key without a trailing number, so
    /// "Pet 1", "Pet 2" and "Pet 3" are one field), names each by its most common spelling and classifies it:
    /// NUMERIC when 80%+ of its values are numbers, CATEGORICAL when not and it has at most 8 distinct short values,
    /// else OTHER. The 10 most frequent fields, most first.
    /// Keys too rare for that can still form a NUMERIC field by sharing words (<see cref="WordGroups"/>).
    /// </summary>
    internal static List<DetectedField> DetectFields(IEnumerable<FieldValueRow> rows)
    {
        var byKey = rows.GroupBy(r => r.Norm).ToList();
        var exact = byKey.Where(g => g.Sum(r => r.Count) >= MinFieldCards).Select(Classify);
        var rare = byKey.Where(g => g.Sum(r => r.Count) < MinFieldCards).SelectMany(g => g).ToList();
        var worded = WordGroups.Find(rare, MinFieldCards, NumericShare).Select(ClassifyWordGroup);

        return exact.Concat(worded)
            .OrderByDescending(f => f.Count).ThenBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
            .Take(MaxFields)
            .ToList();
    }

    /// <summary>A word group is always NUMERIC; it lists each card's differing words with its number.</summary>
    private static DetectedField ClassifyWordGroup(WordGroups.Group group)
    {
        var count = group.Members.Sum(m => m.Row.Count);
        var numbers = group.Members.Where(m => m.Row.Number is not null).ToList();
        return new DetectedField
        {
            Key = group.Key,
            Count = count,
            Kind = FieldKind.NUMERIC,
            Numeric = Summarize(numbers.Select(m => m.Row).ToList(), count - numbers.Sum(m => m.Row.Count)),
            Items = numbers
                .OrderByDescending(m => m.Row.Number).ThenBy(m => m.Label, StringComparer.OrdinalIgnoreCase)
                .Take(MaxItems)
                .Select(m => new FieldItem { Label = m.Label, Value = m.Row.Number!.Value })
                .ToList(),
        };
    }

    private static DetectedField Classify(IGrouping<string, FieldValueRow> field)
    {
        var count = field.Sum(r => r.Count);
        var key = field
            .GroupBy(r => r.Spelling)
            .OrderByDescending(g => g.Sum(r => r.Count)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .First().Key;

        var numbers = field.Where(r => r.Number is not null).ToList();
        var numeric = numbers.Sum(r => r.Count);
        if (numeric > 0 && numeric >= NumericShare * count)
        {
            return new DetectedField { Key = key, Count = count, Kind = FieldKind.NUMERIC, Numeric = Summarize(numbers, count - numeric) };
        }

        var values = field
            .GroupBy(r => r.Text ?? "")
            .Select(g => new ValueCount { Value = g.Key, Count = g.Sum(r => r.Count) })
            .ToList();
        if (!field.Any(r => r.Long) && values.Count <= MaxCategories)
        {
            var sorted = values.OrderByDescending(v => v.Count).ThenBy(v => v.Value, StringComparer.Ordinal).ToList();
            return new DetectedField { Key = key, Count = count, Kind = FieldKind.CATEGORICAL, Values = sorted };
        }

        return new DetectedField { Key = key, Count = count, Kind = FieldKind.OTHER };
    }

    private static NumericSummary Summarize(List<FieldValueRow> numbers, int nonNumeric)
    {
        var n = numbers.Sum(r => r.Count);
        var min = numbers.Min(r => r.Number!.Value);
        var max = numbers.Max(r => r.Number!.Value);
        var avg = numbers.Sum(r => r.Number!.Value * r.Count) / n;

        List<HistogramBin> bins;
        if (min == max)
        {
            bins = [new HistogramBin { From = min, To = max, Count = n }];
        }
        else
        {
            var width = (max - min) / Bins;
            var counts = new int[Bins];
            foreach (var r in numbers)
            {
                counts[Math.Min(Bins - 1, (int)((r.Number!.Value - min) / width))] += r.Count; // max goes in the last bin
            }

            bins = counts.Select((c, i) => new HistogramBin { From = min + i * width, To = i == Bins - 1 ? max : min + (i + 1) * width, Count = c }).ToList();
        }

        return new NumericSummary { Min = min, Avg = avg, Max = max, NonNumeric = nonNumeric, Bins = bins };
    }
}
