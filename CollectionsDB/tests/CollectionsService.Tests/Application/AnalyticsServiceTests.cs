using CollectionsDB.Application.Analytics;
using CollectionsDB.Persistence.Repositories;
using NSubstitute;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Application;

public class AnalyticsServiceTests
{
    // A Wednesday, so the current week started on Monday 2026-12-14.
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);

    private readonly IAnalyticsRepository _repository = Substitute.For<IAnalyticsRepository>();
    private readonly ICollectionsRepository _collections = Substitute.For<ICollectionsRepository>();
    private AnalyticsService Service => new(_repository, _collections, new FixedTime(Now));

    private static FieldValueRow Value(string key, double? number, string? text, int count = 1, bool isLong = false) =>
        new(key.Trim().ToLowerInvariant(), key.Trim(), number, text, isLong, count);

    private static AnalyticsRows Rows(
        List<CollectionRow>? collections = null, List<CollectionCardStats>? perCollection = null,
        List<DateTimeOffset>? created = null, List<ChecklistRow>? checklists = null) =>
        new(0, 0, 0, [], collections ?? [], perCollection ?? [], created ?? [], checklists ?? [], []);

    [Fact]
    public async Task UnknownCollection_IsNull_WithoutReading()
    {
        _collections.CollectionExistsAsync("missing").Returns(false);

        Assert.Null(await Service.GetOverviewAsync("missing"));
        await _repository.DidNotReceiveWithAnyArgs().GetRowsAsync(default, default, default);
    }

    [Fact]
    public void StartOfWeek_IsMondayUtc()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero), AnalyticsService.StartOfWeek(Now));
        // Sunday late evening in UTC+3 is still Sunday's week in UTC.
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
            AnalyticsService.StartOfWeek(new DateTimeOffset(2026, 12, 13, 23, 30, 0, TimeSpan.FromHours(3))));
    }

    [Fact]
    public async Task Weekly_Has12Weeks_OldestFirst_WithEmptyWeeksAsZero()
    {
        var thisWeek = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        var firstWeek = thisWeek.AddDays(-77);
        _repository.GetRowsAsync(null, firstWeek, Now.AddDays(-30))
            .Returns(Rows(created: [thisWeek.AddHours(1), thisWeek.AddDays(2), firstWeek, firstWeek.AddDays(13)]));

        var weekly = (await Service.GetOverviewAsync(null))!.Weekly;

        Assert.Equal(12, weekly.Count);
        Assert.Equal(firstWeek, weekly.First().WeekStart);
        Assert.Equal(thisWeek, weekly.Last().WeekStart);
        Assert.Equal([1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2], weekly.Select(w => w.Count));
    }

    [Fact]
    public async Task CollectionLists_AreRankedAndCut_AndEmptyForOneCollection()
    {
        var cols = Enumerable.Range(1, 7).Select(i => new CollectionRow($"c{i}", $"C{i}", "📚", i)).ToList();
        var old = Now.AddDays(-200);
        var stats = new List<CollectionCardStats>
        {
            new("c1", 10, 0, old), new("c2", 3, 3, Now), new("c3", 8, 1, Now), new("c4", 8, 0, Now.AddDays(-100)),
            new("c5", 1, 5, Now), new("c6", 2, 0, Now.AddDays(-40)), new("c7", 9, 2, Now),
        };
        var rows = Rows(cols, stats, checklists: [new("c1", 1, 4), new("c2", 3, 3), new("c3", 0, 2)]);
        _repository.GetRowsAsync(Arg.Any<string?>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>()).Returns(rows);
        _collections.CollectionExistsAsync("c1").Returns(true);

        var all = (await Service.GetOverviewAsync(null))!;

        Assert.Equal(7, all.Totals.Collections);
        Assert.Equal(["c1", "c7", "c3", "c4", "c2"], all.TopCollections.Select(c => c.Id)); // ties: collection order
        Assert.Equal(["c5", "c2", "c7"], all.ActiveCollections.Select(c => c.Id));
        Assert.Equal([5, 3, 2], all.ActiveCollections.Select(c => c.Count));
        Assert.Equal(["c1", "c4"], all.StaleCollections.Select(c => c.Id)); // least recently changed first
        Assert.Equal(old, all.StaleCollections.First().LastChangedAt);
        Assert.Equal(["c3", "c1", "c2"], all.Checklists.Select(c => c.CollectionId)); // least complete first

        var one = (await Service.GetOverviewAsync("c1"))!;
        Assert.Null(one.Totals.Collections);
        Assert.Empty(one.TopCollections);
        Assert.Empty(one.ActiveCollections);
        Assert.Empty(one.StaleCollections);
    }

    [Fact]
    public void NumericField_SummarizesNumbers_AndCountsTheRest()
    {
        var rows = new[] { 10.0, 20, 30, 40, 50 }.Select(n => Value("Score", n, n.ToString())).Append(Value("score ", null, "n/a"));

        var field = Assert.Single(AnalyticsService.DetectFields(rows));

        Assert.Equal(("Score", 6, FieldKind.NUMERIC), (field.Key, field.Count, field.Kind));
        Assert.Equal((10, 30, 50, 1), (field.Numeric!.Min, field.Numeric.Avg, field.Numeric.Max, field.Numeric.NonNumeric));
        Assert.Equal(5, field.Numeric.Bins.Count);
        Assert.Equal([1, 1, 1, 1, 1], field.Numeric.Bins.Select(b => b.Count)); // 50 (= max) lands in the last bin
        Assert.Equal((10, 18), (field.Numeric.Bins.First().From, field.Numeric.Bins.First().To));
        Assert.Equal(50, field.Numeric.Bins.Last().To);
    }

    [Fact]
    public void NumericField_WithOneDistinctValue_HasOneBin()
    {
        var field = Assert.Single(AnalyticsService.DetectFields([Value("Rating", 5, "5", count: 4)]));

        var bin = Assert.Single(field.Numeric!.Bins);
        Assert.Equal((5, 5, 4), (bin.From, bin.To, bin.Count));
    }

    [Fact]
    public void BelowEightyPercentNumbers_IsNotNumeric()
    {
        var rows = new[] { Value("Size", 1, "1", 3), Value("Size", null, "big", 1) }; // 75%

        Assert.Equal(FieldKind.CATEGORICAL, Assert.Single(AnalyticsService.DetectFields(rows)).Kind);
    }

    [Fact]
    public void CategoricalField_ListsValues_MostFirst_AndKeepsTheCommonSpelling()
    {
        var rows = new[] { Value("Status", null, "done", 5), Value("status", null, "done", 2), Value("Status", null, "todo", 3) };

        var field = Assert.Single(AnalyticsService.DetectFields(rows));

        Assert.Equal(("Status", 10, FieldKind.CATEGORICAL), (field.Key, field.Count, field.Kind));
        Assert.Equal([("done", 7), ("todo", 3)], field.Values!.Select(v => (v.Value, v.Count)));
    }

    [Fact]
    public void ManyDistinctOrLongValues_IsOther()
    {
        var many = Enumerable.Range(0, 9).Select(i => Value("Note", null, $"text {i}"));
        var longOnes = new[] { Value("Story", null, "short", 2), Value("Story", null, new string('x', 100), 1, isLong: true) };

        var fields = AnalyticsService.DetectFields(many.Concat(longOnes));

        Assert.All(fields, f => Assert.Equal(FieldKind.OTHER, f.Kind));
        Assert.All(fields, f => Assert.Null(f.Values));
    }

    [Fact]
    public void RareKeys_SharingTheirStart_FormANumericField_ListingEachCard()
    {
        var rows = new[] { Value("Grades in math", 100, "100"), Value("Grades in English", 89, "89"), Value("Grades in history", 76, "76") };

        var field = Assert.Single(AnalyticsService.DetectFields(rows));

        Assert.Equal(("Grades in …", 3, FieldKind.NUMERIC), (field.Key, field.Count, field.Kind));
        Assert.Equal((76, 100), (field.Numeric!.Min, field.Numeric.Max));
        Assert.Equal([("math", 100), ("English", 89), ("history", 76)], field.Items!.Select(i => (i.Label, i.Value)));
    }

    [Fact]
    public void RareKeys_SharingTheirEnd_Group_IgnoringCaseAndPlurals()
    {
        var rows = new[] { Value("Math grade", 90, "90"), Value("English Grades", 80, "80"), Value("Art grade", 70, "70") };

        var field = Assert.Single(AnalyticsService.DetectFields(rows));

        Assert.Equal(("… grade", 3), (field.Key, field.Count));
        Assert.Equal(["Math", "English", "Art"], field.Items!.Select(i => i.Label));
    }

    [Fact]
    public void SharedWords_DoNotGroup_TextValues_OrOnlyFillerWords()
    {
        var text = new[] { Value("Best movie", null, "Alien"), Value("Best book", null, "Dune"), Value("Best song", null, "Hey") };
        var filler = new[] { Value("My trip", 1, "1"), Value("My cat", 2, "2"), Value("My job", 3, "3") };

        Assert.Empty(AnalyticsService.DetectFields(text));
        Assert.Empty(AnalyticsService.DetectFields(filler));
    }

    [Fact]
    public void KeysThatAreFieldsAlready_StayOutOfWordGroups()
    {
        var rows = new[]
        {
            Value("Grades in math", 100, "100", count: 3), Value("Grades in English", 89, "89"), Value("Grades in art", 70, "70"),
        };

        var field = Assert.Single(AnalyticsService.DetectFields(rows)); // the 2 rare keys are too few for a group

        Assert.Equal(("Grades in math", 3), (field.Key, field.Count));
        Assert.Null(field.Items);
    }

    [Fact]
    public void Fields_NeedThreeCards_AndOnlyTheTenMostFrequentAreKept()
    {
        var rows = Enumerable.Range(1, 12).Select(i => Value($"Key{i:D2}", null, "v", count: i + 2)).Append(Value("Rare", null, "v", 2));

        var fields = AnalyticsService.DetectFields(rows);

        Assert.Equal(10, fields.Count);
        Assert.Equal("Key12", fields[0].Key);
        Assert.DoesNotContain(fields, f => f.Key is "Rare" or "Key01" or "Key02");
    }
}

file sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
