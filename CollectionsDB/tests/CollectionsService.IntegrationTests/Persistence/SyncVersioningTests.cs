using CollectionsDB.Domain.Collections;
using CollectionsService.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Persistence;

/// <summary>The triggers in sync_versioning.sql (invisible to EF), EfSyncRepository and SyncService over them.</summary>
[Collection(PostgresCollection.Name)]
public class SyncVersioningTests(PostgresFixture fixture)
{
    private Task<long> CounterAsync(string userId) =>
        fixture.ScalarAsync<long>("SELECT version FROM collections.user_versions WHERE user_id = $1", userId);

    [Fact]
    public async Task EveryWrite_TakesTheUsersNextVersion_FromTheTriggers()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        var card = Data.Card("Dog", "Rex");

        await scope.Collections.CreateCollectionAsync(collection);
        Assert.Equal(1, collection.Version); // read back from the INSERT
        await scope.Collections.CreateCardAsync(collection.Id, card);
        Assert.Equal(2, card.Version);
        await scope.Collections.UpdateCollectionAsync(collection.Id, "Renamed", "", "🐕"); // ExecuteUpdate: no EF change tracking
        Assert.Equal(3L, await scope.Db.Collections.Select(c => c.Version).SingleAsync());
        await scope.Collections.UpdateCardAsync(collection.Id, Data.Card("Dog", "Max", id: card.Id));
        Assert.Equal(4, card.Version);       // `card` is the tracked entity the update wrote to
        await scope.Collections.DeleteCardAsync(collection.Id, card.Id);                  // ExecuteDelete

        var tombstone = await scope.Db.Tombstones.SingleAsync();
        Assert.Equal(("card", card.Id, collection.Id, 5L), (tombstone.Kind, tombstone.EntityId, tombstone.CollectionId, tombstone.Version));
        Assert.Equal(5L, await CounterAsync(scope.UserId));
    }

    [Fact]
    public async Task EachUser_HasTheirOwnCounter()
    {
        await using var first = fixture.As(Data.NewUser());
        await using var second = fixture.As(Data.NewUser());

        await first.Collections.CreateCollectionAsync(Data.Collection());
        await first.Collections.CreateCollectionAsync(Data.Collection());
        var collection = Data.Collection();
        await second.Collections.CreateCollectionAsync(collection);

        Assert.Equal(2L, await CounterAsync(first.UserId));
        Assert.Equal(1, collection.Version);
    }

    [Fact]
    public async Task DeletingACollection_WritesATombstoneForItAndEachCascadedCard()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        await scope.Collections.CreateCardAsync(collection.Id, Data.Card("a", "1"));
        await scope.Collections.CreateCardAsync(collection.Id, Data.Card("b", "2"));

        await scope.Collections.RemoveCollectionAsync(collection.Id);

        var tombstones = await scope.Db.Tombstones.OrderBy(t => t.Version).ToListAsync();
        Assert.Equal(2, tombstones.Count(t => t.Kind == "card" && t.CollectionId == collection.Id));
        Assert.Single(tombstones, t => t.Kind == "collection" && t.EntityId == collection.Id && t.CollectionId is null);
        Assert.Equal([4L, 5L, 6L], tombstones.Select(t => t.Version));
    }

    [Fact]
    public async Task Reset_ReturnsTheCounterAndEveryCollectionInOrdinalOrder()
    {
        await using var scope = fixture.As(Data.NewUser());
        var first = Data.Collection(title: "First");
        var second = Data.Collection(title: "Second");
        await scope.Collections.CreateCollectionAsync(first);
        await scope.Collections.CreateCollectionAsync(second);
        await scope.Collections.CreateCardAsync(first.Id, Data.Card("a", "1"));

        var rows = await scope.Sync.GetChangesAsync(0, 500);

        Assert.True(rows.Reset);
        Assert.Equal(3, rows.CurrentVersion);
        Assert.Equal([first.Id, second.Id], rows.Collections.Select(c => c.Id));
        Assert.Empty(rows.Cards);
        Assert.True(rows.Collections[0].Ordinal < rows.Collections[1].Ordinal);
    }

    [Fact]
    public async Task NewUser_ResetIsEmpty_AtVersionZero()
    {
        await using var scope = fixture.As(Data.NewUser());

        var rows = await scope.Sync.GetChangesAsync(0, 500);

        Assert.Equal(0, rows.CurrentVersion);
        Assert.Empty(rows.Collections);
    }

    [Fact]
    public async Task Delta_ReturnsOnlyRowsAfterSince_FromEveryTable()
    {
        await using var scope = fixture.As(Data.NewUser());
        var old = Data.Collection();
        await scope.Collections.CreateCollectionAsync(old);                       // v1
        var gone = Data.Card("gone", "x");
        await scope.Collections.CreateCardAsync(old.Id, gone);                    // v2
        var fresh = Data.Collection();
        await scope.Collections.CreateCollectionAsync(fresh);                     // v3
        var card = Data.Card("new", "y");
        await scope.Collections.CreateCardAsync(fresh.Id, card);                  // v4
        await scope.Collections.DeleteCardAsync(old.Id, gone.Id);                 // v5

        var rows = await scope.Sync.GetChangesAsync(2, 500);

        Assert.False(rows.Reset);
        Assert.Equal([fresh.Id], rows.Collections.Select(c => c.Id));
        Assert.Equal([card.Id], rows.Cards.Select(c => c.Id));
        Assert.Equal([gone.Id], rows.Tombstones.Select(t => t.EntityId));
    }

    [Fact]
    public async Task SyncService_PagesThroughEveryChangeOnce_InVersionOrder()
    {
        await using var scope = fixture.As(Data.NewUser());
        var reset = await scope.SyncService.GetChangesAsync(0, 500);             // creates the inbox
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        var cards = Enumerable.Range(0, 4).Select(i => Data.Card($"card {i}", "", rank: $"a{i}")).ToList();
        foreach (var card in cards) await scope.Collections.CreateCardAsync(collection.Id, card);
        await scope.Collections.DeleteCardAsync(collection.Id, cards[0].Id);
        await scope.Collections.UpdateCollectionAsync(collection.Id, "Renamed", "", "📚");

        var seen = new List<long>();
        var since = reset.Version;
        var pages = 0;
        while (true)
        {
            var page = await scope.SyncService.GetChangesAsync(since, 2);
            pages++;
            seen.AddRange(page.Collections.Select(c => c.Version)
                .Concat(page.Cards.Select(c => c.Version))
                .Concat(page.Deleted.Select(t => t.Version)));
            since = page.Version;
            if (!page.HasMore) break;
        }

        // 5 rows changed after the reset: the renamed collection, the 3 remaining cards and 1 tombstone (the first
        // card's own row is gone). Each version comes back once, 2 per page, and the last page ends at the counter.
        Assert.Equal(5, seen.Count);
        Assert.Equal(seen.Distinct().Order(), seen.Order());
        Assert.Equal(await CounterAsync(scope.UserId), since);
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task SyncService_SinceZero_CreatesTheInboxOnce()
    {
        await using var scope = fixture.As(Data.NewUser());

        await scope.SyncService.GetChangesAsync(0, 500);
        var reset = await scope.SyncService.GetChangesAsync(0, 500);

        var inbox = Assert.Single(reset.Collections);
        Assert.Equal((InboxId.For(scope.UserId), CollectionKind.INBOX), (inbox.Id, inbox.Kind));
    }

    [Fact]
    public async Task Purge_DeletesOldTombstones_AndForcesAResetBelowThem()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);                // v1
        var card = Data.Card("old", "x");
        await scope.Collections.CreateCardAsync(collection.Id, card);             // v2
        await scope.Collections.DeleteCardAsync(collection.Id, card.Id);          // v3: tombstone
        await fixture.ExecuteAsync(
            """UPDATE collections.tombstones SET deleted_at = now() - interval '40 days' WHERE "UserId" = $1""", scope.UserId);
        var recent = Data.Card("recent", "y");
        await scope.Collections.CreateCardAsync(collection.Id, recent);           // v4
        await scope.Collections.DeleteCardAsync(collection.Id, recent.Id);        // v5: tombstone, kept

        var purged = await scope.Sync.PurgeTombstonesAsync(30, CancellationToken.None);

        Assert.True(purged >= 1);
        Assert.Equal([5L], await scope.Db.Tombstones.Select(t => t.Version).ToListAsync());
        Assert.Equal(3L, await fixture.ScalarAsync<long>(
            "SELECT purged_before FROM collections.user_versions WHERE user_id = $1", scope.UserId));
        Assert.True((await scope.Sync.GetChangesAsync(2, 500)).Reset);           // would miss deletion v3
        Assert.False((await scope.Sync.GetChangesAsync(3, 500)).Reset);
    }
}
