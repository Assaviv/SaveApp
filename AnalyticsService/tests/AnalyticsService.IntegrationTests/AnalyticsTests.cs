using System.Net;
using System.Net.Http.Json;
using SaveApp.Analytics.IntegrationTests.Support;
using SaveApp.Contracts;

namespace SaveApp.Analytics.IntegrationTests;

/// <summary>GET api/Analytics/overview against real data: the spec's acceptance criteria, scopes and tenant isolation.</summary>
[Collection(PostgresCollection.Name)]
public class AnalyticsTests(PostgresFixture fixture)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = AnalyticsApi.Json;

    /// <summary>A fresh user: its id (to seed cards as CollectionsService stores them) and an analytics client.</summary>
    private sealed record User(string Id, HttpClient Client);

    private User NewUser()
    {
        var id = $"user-{Guid.NewGuid()}";
        return new User(id, fixture.Api.ClientFor(id));
    }

    private Task<string> CreateCollectionAsync(User user, string title) => fixture.CreateCollectionAsync(user.Id, title);

    private Task CreateCardAsync(User user, string collectionId, CardType type, string key, object? value,
        bool archived = false, bool favorite = false, DateTimeOffset? createdAt = null) =>
        fixture.CreateCardAsync(user.Id, collectionId, type, key, value, archived, favorite, createdAt);

    private static async Task<AnalyticsOverviewResponse> OverviewAsync(User user, string? collectionId = null) =>
        (await user.Client.GetFromJsonAsync<AnalyticsOverviewResponse>(
            collectionId is null ? "api/Analytics/overview" : $"api/Analytics/overview?collectionId={collectionId}", Json))!;

    /// <summary>The spec's seed: 5 checkboxes (2 done) and Score on 6 cards, one of them "n/a".</summary>
    private async Task<string> SeedAsync(User client)
    {
        var id = await CreateCollectionAsync(client, "Games");
        foreach (var done in new[] { true, true, false, false, false })
            await CreateCardAsync(client, id, CardType.CHECKBOX, "Task", done);
        foreach (var score in new object[] { "10", "20", "30", "40", 50 })
            await CreateCardAsync(client, id, CardType.KEY_VALUE, "Score", score);
        await CreateCardAsync(client, id, CardType.KEY_VALUE, "score ", "n/a");
        return id;
    }

    [Fact]
    public async Task NewUser_GetsEmptyInsights()
    {
        var overview = await OverviewAsync(NewUser());

        Assert.Equal((0, 0, 0, 0), (overview.Totals.Cards, overview.Totals.Collections!.Value, overview.Totals.Favorites, overview.Totals.Archived));
        Assert.Empty(overview.ByType);
        Assert.Equal(12, overview.Weekly.Count);
        Assert.All(overview.Weekly, w => Assert.Equal(0, w.Count));
        Assert.Empty(overview.Checklists);
        Assert.Empty(overview.Fields);
    }

    [Fact]
    public async Task SeededCollection_ShowsChecklistProgress_AndANumericField()
    {
        var client = NewUser();
        var id = await SeedAsync(client);

        var overview = await OverviewAsync(client, id);

        var checklist = Assert.Single(overview.Checklists);
        Assert.Equal((id, 2, 5), (checklist.CollectionId, checklist.Done, checklist.Total));

        var score = Assert.Single(overview.Fields);
        Assert.Equal(("Score", 6, FieldKind.NUMERIC), (score.Key, score.Count, score.Kind));
        Assert.Equal((10, 30, 50, 1), (score.Numeric!.Min, score.Numeric.Avg, score.Numeric.Max, score.Numeric.NonNumeric));

        Assert.Equal(11, overview.Totals.Cards);
        Assert.Equal([(CardType.KEY_VALUE, 6), (CardType.CHECKBOX, 5)], overview.ByType.Select(t => (t.CardType, t.Count)));
        Assert.Equal(11, overview.Weekly.Last().Count); // all created this week
    }

    [Fact]
    public async Task Fields_GroupNumberedKeys_ByTheirPrefix()
    {
        var client = NewUser();
        var id = await CreateCollectionAsync(client, "Diary");
        foreach (var part in new[] { "Yesterday part 1", "Yesterday part 2", "yesterday part 3" })
            await CreateCardAsync(client, id, CardType.STORY, part, $"What happened in {part}");
        foreach (var (key, animal) in new[] { ("Pet 1", "dog"), ("Pet #2", "cat"), ("Pet-3", "dog"), ("Pet (4)", "dog") })
            await CreateCardAsync(client, id, CardType.KEY_VALUE, key, animal);
        foreach (var _ in Enumerable.Range(0, 3))
            await CreateCardAsync(client, id, CardType.KEY_VALUE, "2024", "a year");

        var detected = (await OverviewAsync(client, id)).Fields;
        var fields = detected.ToDictionary(f => f.Key);

        Assert.Equal(["Pet", "2024", "Yesterday part"], detected.Select(f => f.Key)); // most cards first, then by name
        Assert.Equal(3, fields["Yesterday part"].Count);
        var pet = fields["Pet"];
        Assert.Equal((4, FieldKind.CATEGORICAL), (pet.Count, pet.Kind));
        Assert.Equal([("dog", 3), ("cat", 1)], pet.Values!.Select(v => (v.Value, v.Count)));
        Assert.Equal(3, fields["2024"].Count); // a key that is only a number stays whole
    }

    [Fact]
    public async Task Fields_GroupNumberKeys_SharingTheirFirstOrLastWords()
    {
        var client = NewUser();
        var id = await CreateCollectionAsync(client, "School");
        foreach (var (key, grade) in new[] { ("Grades in math", "100"), ("Grades in English", "89"), ("Grades in history", "76") })
            await CreateCardAsync(client, id, CardType.KEY_VALUE, key, grade);
        foreach (var (key, grade) in new[] { ("Math grade", 90), ("English grade", 80), ("Art grade", 70) })
            await CreateCardAsync(client, id, CardType.KEY_VALUE, key, grade); // JSON numbers this time
        foreach (var (key, name) in new[] { ("Best movie", "Alien"), ("Best book", "Dune"), ("Best song", "Hey") })
            await CreateCardAsync(client, id, CardType.KEY_VALUE, key, name);

        var fields = (await OverviewAsync(client, id)).Fields.ToDictionary(f => f.Key);

        Assert.Equal(["Grades in …", "… grade"], fields.Keys.Order(StringComparer.Ordinal)); // "Best …" has text values, so no group
        Assert.Equal([("math", 100), ("English", 89), ("history", 76)], fields["Grades in …"].Items!.Select(i => (i.Label, i.Value)));
        Assert.Equal(80, fields["… grade"].Numeric!.Avg);
    }

    [Fact]
    public async Task Scope_LimitsEverySection_ToThatCollection()
    {
        var client = NewUser();
        var games = await SeedAsync(client);
        var books = await CreateCollectionAsync(client, "Books");
        await CreateCardAsync(client, books, CardType.SUBJECT, "Dune", "");
        await CreateCardAsync(client, books, CardType.CHECKBOX, "Read", true);

        var all = await OverviewAsync(client);
        var one = await OverviewAsync(client, books);

        Assert.Equal((13, 2), (all.Totals.Cards, all.Totals.Collections!.Value));
        Assert.Equal([games, books], all.TopCollections.Select(c => c.Id));
        Assert.Equal([games, books], all.Checklists.Select(c => c.CollectionId)); // 2/5 before 1/1: least complete first
        Assert.Equal([games, books], all.ActiveCollections.Select(c => c.Id));

        Assert.Equal(2, one.Totals.Cards);
        Assert.Null(one.Totals.Collections);
        Assert.Equal([(CardType.CHECKBOX, 1), (CardType.SUBJECT, 1)], one.ByType.Select(t => (t.CardType, t.Count)));
        Assert.Equal((books, 1, 1), (one.Checklists.Single().CollectionId, one.Checklists.Single().Done, one.Checklists.Single().Total));
        Assert.Empty(one.Fields);
        Assert.Empty(one.TopCollections);
        Assert.Equal(2, one.Weekly.Sum(w => w.Count));
    }

    [Fact]
    public async Task ArchivedCards_ChangeOnlyTheArchivedTile()
    {
        var client = NewUser();
        var id = await SeedAsync(client);
        var before = await OverviewAsync(client, id);

        await CreateCardAsync(client, id, CardType.CHECKBOX, "Old task", true, archived: true, favorite: true);
        await CreateCardAsync(client, id, CardType.KEY_VALUE, "Score", "99", archived: true);
        var after = await OverviewAsync(client, id);

        Assert.Equal((0, 2), (before.Totals.Archived, after.Totals.Archived));
        Assert.Equal((before.Totals.Cards, before.Totals.Favorites), (after.Totals.Cards, after.Totals.Favorites));
        Assert.Equal(before.ByType.Select(t => t.Count), after.ByType.Select(t => t.Count));
        Assert.Equal(before.Weekly.Select(w => w.Count), after.Weekly.Select(w => w.Count));
        Assert.Equal((2, 5), (after.Checklists.Single().Done, after.Checklists.Single().Total));
        Assert.Equal((6, 50.0), (after.Fields.Single().Count, after.Fields.Single().Numeric!.Max));
    }

    [Fact]
    public async Task ACardCreatedOffline_CountsInTheWeekItWasCreated()
    {
        var client = NewUser();
        var id = await CreateCollectionAsync(client, "Trip");

        await CreateCardAsync(client, id, CardType.SUBJECT, "Packed", "", createdAt: DateTimeOffset.UtcNow.AddDays(-14));

        var weekly = (await OverviewAsync(client)).Weekly.ToList();
        Assert.Equal(0, weekly[^1].Count);
        Assert.Equal(1, weekly.Sum(w => w.Count));
        Assert.Equal(1, weekly[^3].Count + weekly[^2].Count); // 14 days ago: two weeks back, or one near a week boundary
    }

    [Fact]
    public async Task WeekStart_TravelsAsADate()
    {
        var raw = await NewUser().Client.GetStringAsync("api/Analytics/overview");

        Assert.Matches("\"weekStart\":\"\\d{4}-\\d{2}-\\d{2}\"", raw);
    }

    [Fact]
    public async Task AnotherUser_NeverSeesTheNumbers()
    {
        var owner = NewUser();
        var id = await SeedAsync(owner);
        var other = NewUser();

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"api/Analytics/overview?collectionId={id}")).StatusCode);
        var theirs = await OverviewAsync(other);
        Assert.Equal((0, 0), (theirs.Totals.Cards, theirs.Totals.Collections!.Value));
        Assert.Empty(theirs.Fields);
        Assert.Empty(theirs.Checklists);
    }

    [Fact]
    public async Task UnknownCollection_Is404()
    {
        var response = await NewUser().Client.GetAsync($"api/Analytics/overview?collectionId={Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
