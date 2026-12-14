using CollectionsDB.Application.Collections;
using CollectionsDB.Application.Sync;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;
using CollectionsDB.Persistence.Repositories;
using NSubstitute;

namespace CollectionsService.Tests.Application;

public class SyncServiceTests
{
    private readonly ISyncRepository _repository = Substitute.For<ISyncRepository>();
    private readonly ICollectionsService _collections = Substitute.For<ICollectionsService>();
    private SyncService Service => new(_repository, _collections);

    private static Collection Col(long version) => new() { Id = $"col-{version}", Version = version };
    private static Card Card(long version) => new() { Id = $"card-{version}", Version = version };
    private static Tombstone Tomb(long version) => new() { Kind = "card", EntityId = $"del-{version}", Version = version };

    private void Rows(long since, int limit, ChangeRows rows) =>
        _repository.GetChangesAsync(since, limit).Returns(rows);

    [Fact]
    public async Task SinceZero_EnsuresTheInbox_BeforeReading()
    {
        Rows(0, 500, new ChangeRows(3, true, [], [], []));

        await Service.GetChangesAsync(0, 500);

        Received.InOrder(() =>
        {
            _collections.EnsureInboxAsync();
            _repository.GetChangesAsync(0, 500);
        });
    }

    [Fact]
    public async Task Delta_DoesNotTouchTheInbox()
    {
        Rows(5, 500, new ChangeRows(5, false, [], [], []));

        await Service.GetChangesAsync(5, 500);

        await _collections.DidNotReceive().EnsureInboxAsync();
    }

    [Fact]
    public async Task Reset_ReturnsCurrentVersionAndCollectionsOnly()
    {
        // The repository already dropped cards and tombstones; make sure a stray one never leaks out.
        Rows(0, 500, new ChangeRows(42, true, [Col(1), Col(30)], [Card(2)], [Tomb(3)]));

        var changes = await Service.GetChangesAsync(0, 500);

        Assert.True(changes.Reset);
        Assert.False(changes.HasMore);
        Assert.Equal(42, changes.Version);
        Assert.Equal(2, changes.Collections.Count);
        Assert.Empty(changes.Cards);
        Assert.Empty(changes.Deleted);
    }

    [Fact]
    public async Task NoChanges_ReturnsTheCurrentVersion()
    {
        Rows(7, 500, new ChangeRows(7, false, [], [], []));

        var changes = await Service.GetChangesAsync(7, 500);

        Assert.Equal(7, changes.Version);
        Assert.False(changes.HasMore);
        Assert.False(changes.Reset);
    }

    [Fact]
    public async Task FewerRowsThanLimit_ReturnsAll_VersionIsTheHighest()
    {
        Rows(5, 10, new ChangeRows(9, false, [Col(6)], [Card(8)], [Tomb(7)]));

        var changes = await Service.GetChangesAsync(5, 10);

        Assert.Equal(8, changes.Version);
        Assert.False(changes.HasMore);
        Assert.Single(changes.Collections);
        Assert.Single(changes.Cards);
        Assert.Single(changes.Deleted);
    }

    [Fact]
    public async Task MoreRowsThanLimit_MergesTablesInVersionOrder_AndCutsAtLimit()
    {
        // Versions across tables: 6 (col), 7 (card), 8 (card), 9 (col), 10 (tombstone). limit 3 → 6, 7, 8.
        Rows(5, 3, new ChangeRows(10, false, [Col(6), Col(9)], [Card(7), Card(8)], [Tomb(10)]));

        var changes = await Service.GetChangesAsync(5, 3);

        Assert.True(changes.HasMore);
        Assert.Equal(8, changes.Version);
        Assert.Equal(["col-6"], changes.Collections.Select(c => c.Id));
        Assert.Equal(["card-7", "card-8"], changes.Cards.Select(c => c.Id));
        Assert.Empty(changes.Deleted);
    }

    [Fact]
    public async Task ExactlyLimitRows_HasNoMore()
    {
        Rows(1, 2,new ChangeRows(3, false, [Col(2)], [Card(3)], []));

        var changes = await Service.GetChangesAsync(1, 2);

        Assert.False(changes.HasMore);
        Assert.Equal(3, changes.Version);
    }
}
