using System.Text.Json;
using CollectionsService.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Persistence;

/// <summary>
/// Every repository write publishes its events in the write's transaction (01-cap-outbox): the right type,
/// the row's (or tombstone's) version, and nothing for no-ops.
/// </summary>
[Collection(PostgresCollection.Name)]
public class EventOutboxTests(PostgresFixture fixture)
{
    private static async Task<(UserScope Scope, string CollectionId)> WithCollectionAsync(PostgresFixture fixture)
    {
        var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        return (scope, collection.Id);
    }

    [Fact]
    public async Task CreateCollection_PublishesCreated_WithTheRowsVersion_OnceOnReplay()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();

        await scope.Collections.CreateCollectionAsync(collection);
        await scope.Collections.CreateCollectionAsync(Data.Collection(collection.Id, "Replayed"));

        var e = Assert.Single(scope.Events.Published);
        var row = await scope.Db.Collections.AsNoTracking().SingleAsync(c => c.Id == collection.Id);
        Assert.Equal(CollectionsEventType.COLLECTION_CREATED, e.Type);
        Assert.Equal(scope.UserId, e.UserId);
        Assert.Equal(row.Version, e.Version);
        Assert.Equal(collection.Id, e.Collection!.Id);
        Assert.Equal("Pets", e.Collection.Title);
    }

    [Fact]
    public async Task TryCreateInbox_PublishesCreated_OnlyTheFirstTime()
    {
        await using var scope = fixture.As(Data.NewUser());
        var inbox = Data.Collection();
        inbox.Kind = CollectionKind.INBOX;

        Assert.True(await scope.Collections.TryCreateInboxAsync(inbox));
        scope.Db.ChangeTracker.Clear();                          // a later request has its own context
        Assert.False(await scope.Collections.TryCreateInboxAsync(Data.Collection(inbox.Id)));

        Assert.Equal(CollectionsEventType.COLLECTION_CREATED, Assert.Single(scope.Events.Published).Type);
    }

    [Fact]
    public async Task UpdateCollection_PublishesUpdated_ButNotForAMissingOne()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;

        Assert.True(await scope.Collections.UpdateCollectionAsync(id, "Dogs", "good ones", "🐕"));
        Assert.False(await scope.Collections.UpdateCollectionAsync(Data.NewId(), "x", "", ""));

        var e = scope.Events.Published[^1];
        var row = await scope.Db.Collections.AsNoTracking().SingleAsync(c => c.Id == id);
        Assert.Equal(2, scope.Events.Published.Count);
        Assert.Equal(CollectionsEventType.COLLECTION_UPDATED, e.Type);
        Assert.Equal(row.Version, e.Version);
        Assert.Equal("Dogs", e.Collection!.Title);
    }

    [Fact]
    public async Task CreateCard_PublishesCreated_NotOnReplay_NorForAMissingCollection()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var card = Data.Card("Dog", "Rex");

        await scope.Collections.CreateCardAsync(id, card);
        await scope.Collections.CreateCardAsync(id, Data.Card("Replayed", "x", id: card.Id));
        await scope.Collections.CreateCardAsync(Data.NewId(), Data.Card("Orphan", "x"));

        var e = Assert.Single(scope.Events.Published, e => e.Card is not null);
        var row = await scope.Db.Cards.AsNoTracking().SingleAsync(c => c.Id == card.Id);
        Assert.Equal(CollectionsEventType.CARD_CREATED, e.Type);
        Assert.Equal(row.Version, e.Version);
        Assert.Equal(id, e.Card!.CollectionId);
        Assert.Equal("Dog", e.Card.Key);
    }

    [Fact]
    public async Task UpdateCard_PublishesUpdated_OnlyWhenSomethingChanged()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var card = Data.Card("Dog", "Rex");
        await scope.Collections.CreateCardAsync(id, card);
        scope.Db.ChangeTracker.Clear();

        Assert.True(await scope.Collections.UpdateCardAsync(id, Data.Card("Dog", "Rex", id: card.Id)));
        scope.Db.ChangeTracker.Clear();
        Assert.True(await scope.Collections.UpdateCardAsync(id, Data.Card("Dog", "Max", id: card.Id)));

        var updates = scope.Events.Published.Where(e => e.Type == CollectionsEventType.CARD_UPDATED).ToList();
        var row = await scope.Db.Cards.AsNoTracking().SingleAsync(c => c.Id == card.Id);
        var e = Assert.Single(updates);
        Assert.Equal(row.Version, e.Version);
        Assert.Equal("Max", e.Card!.Value!.ToString());
    }

    [Fact]
    public async Task MoveCard_PublishesMoved_ButNotWhenNothingChanges()
    {
        var (scope, from) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var to = Data.Collection(title: "Dogs");
        await scope.Collections.CreateCollectionAsync(to);
        var card = Data.Card("Dog", "Rex", rank: "a0");
        await scope.Collections.CreateCardAsync(from, card);

        Assert.True(await scope.Collections.MoveCardAsync(card.Id, from, "a0"));   // same place: no-op
        Assert.True(await scope.Collections.MoveCardAsync(card.Id, to.Id, "a1"));

        var e = Assert.Single(scope.Events.Published, e => e.Type == CollectionsEventType.CARD_MOVED);
        var row = await scope.Db.Cards.AsNoTracking().SingleAsync(c => c.Id == card.Id);
        Assert.Equal(row.Version, e.Version);
        Assert.Equal(to.Id, e.Card!.CollectionId);
        Assert.Equal("a1", e.Card.Rank);
    }

    [Fact]
    public async Task DeleteCard_PublishesDeleted_WithTheTombstonesVersion_OnceOnReplay()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var card = Data.Card("Dog", "Rex");
        await scope.Collections.CreateCardAsync(id, card);

        await scope.Collections.DeleteCardAsync(id, card.Id);
        await scope.Collections.DeleteCardAsync(id, card.Id);

        var e = Assert.Single(scope.Events.Published, e => e.Type == CollectionsEventType.CARD_DELETED);
        var tombstone = await scope.Db.Tombstones.AsNoTracking().SingleAsync(t => t.EntityId == card.Id);
        Assert.Equal(tombstone.Version, e.Version);
        Assert.Equal(card.Id, e.Deleted!.Id);
    }

    [Fact]
    public async Task RemoveCollection_PublishesEachCardAndTheCollectionDeleted_InVersionOrder()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var cards = new[] { Data.Card("A", "1", "a0"), Data.Card("B", "2", "a1"), Data.Card("C", "3", "a2") };
        foreach (var card in cards) await scope.Collections.CreateCardAsync(id, card);

        await scope.Collections.RemoveCollectionAsync(id);
        await scope.Collections.RemoveCollectionAsync(id);

        var deleted = scope.Events.Published.Where(e => e.Deleted is not null).ToList();
        Assert.Equal(4, deleted.Count);
        Assert.Equal(cards.Select(c => c.Id).Order(), deleted.Where(e => e.Type == CollectionsEventType.CARD_DELETED).Select(e => e.Deleted!.Id).Order());
        Assert.Equal(id, Assert.Single(deleted, e => e.Type == CollectionsEventType.COLLECTION_DELETED).Deleted!.Id);
        Assert.Equal(deleted.Select(e => e.Version).Order(), deleted.Select(e => e.Version));
        var tombstones = await scope.Db.Tombstones.AsNoTracking().Select(t => t.Version).OrderBy(v => v).ToListAsync();
        Assert.Equal(tombstones, deleted.Select(e => e.Version));
    }

    // The three races below: another request holds the row lock with an uncommitted change, so the write under test
    // has already read the old state when it blocks, and continues once the other request commits.
    private static async Task<T> CommitWhileBlockedAsync<T>(PostgresFixture fixture, Func<Task<T>> write, Func<Task> commitOther)
    {
        var running = Task.Run(write);
        for (var i = 0; !running.IsCompleted && i < 200; i++)
        {
            if (await fixture.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND usename = current_user") > 0)
            {
                await commitOther();
                return await running;
            }
            await Task.Delay(50);
        }
        throw new InvalidOperationException("the write never waited for the other request's lock");
    }

    [Fact]
    public async Task UpdateCard_WhileAnotherRequestMovesIt_PublishesTheStoredRow()
    {
        var (scope, from) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var to = Data.Collection(title: "Dogs");
        await scope.Collections.CreateCollectionAsync(to);
        var card = Data.Card("Dog", "Rex");
        await scope.Collections.CreateCardAsync(from, card);
        scope.Db.ChangeTracker.Clear();

        await using var other = fixture.As(scope.UserId);
        await using var tx = await other.Db.Database.BeginTransactionAsync();
        await other.Db.Cards.Where(c => c.Id == card.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CollectionId, to.Id).SetProperty(c => c.Rank, "b5"));
        await CommitWhileBlockedAsync(fixture,
            () => scope.Collections.UpdateCardAsync(from, Data.Card("Dog", "Max", id: card.Id)), () => tx.CommitAsync());

        var e = scope.Events.Published[^1];
        var row = await other.Db.Cards.AsNoTracking().SingleAsync(c => c.Id == card.Id);
        Assert.Equal(CollectionsEventType.CARD_UPDATED, e.Type);
        Assert.Equal(row.Version, e.Version);
        Assert.Equal("Max", e.Card!.Value!.ToString());
        Assert.Equal(to.Id, e.Card.CollectionId);
        Assert.Equal("b5", e.Card.Rank);
    }

    [Fact]
    public async Task MoveCard_WhileAnotherRequestEditsIt_PublishesTheStoredRow()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var card = Data.Card("Dog", "Rex");
        await scope.Collections.CreateCardAsync(id, card);
        scope.Db.ChangeTracker.Clear();

        await using var other = fixture.As(scope.UserId);
        await using var tx = await other.Db.Database.BeginTransactionAsync();
        await other.Db.Cards.Where(c => c.Id == card.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Key, "Cat"));
        await CommitWhileBlockedAsync(fixture, () => scope.Collections.MoveCardAsync(card.Id, id, "c1"), () => tx.CommitAsync());

        var e = scope.Events.Published[^1];
        var row = await other.Db.Cards.AsNoTracking().SingleAsync(c => c.Id == card.Id);
        Assert.Equal(CollectionsEventType.CARD_MOVED, e.Type);
        Assert.Equal(row.Version, e.Version);
        Assert.Equal("Cat", e.Card!.Key);
        Assert.Equal("c1", e.Card.Rank);
    }

    [Fact]
    public async Task RemoveCollection_WhileAnotherRequestAddsACard_PublishesThatCardsDeleteToo()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;

        await using var other = fixture.As(scope.UserId);
        await using var tx = await other.Db.Database.BeginTransactionAsync();
        var late = Data.Card("Late", "x");
        late.CollectionId = id;
        other.Db.Cards.Add(late);
        await other.Db.SaveChangesAsync();
        await CommitWhileBlockedAsync(fixture, async () => { await scope.Collections.RemoveCollectionAsync(id); return true; },
            () => tx.CommitAsync());

        Assert.False(await scope.Db.Cards.AsNoTracking().AnyAsync(c => c.Id == late.Id));
        Assert.Contains(scope.Events.Published, e => e.Type == CollectionsEventType.CARD_DELETED && e.Deleted!.Id == late.Id);
        Assert.Contains(scope.Events.Published, e => e.Type == CollectionsEventType.COLLECTION_DELETED && e.Deleted!.Id == id);
    }

    [Fact]
    public async Task AFailedPublish_RollsTheWriteBack()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var card = Data.Card("Dog", "Rex");
        scope.Events.FailNext = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Collections.CreateCardAsync(id, card));

        scope.Db.ChangeTracker.Clear();
        Assert.False(await scope.Db.Cards.AnyAsync(c => c.Id == card.Id));
        Assert.DoesNotContain(scope.Events.Published, e => e.Card is not null);
    }

    [Fact]
    public async Task EventsCarryNoDataUrls()
    {
        var (scope, id) = await WithCollectionAsync(fixture);
        await using var _ = scope;
        var image = Data.Card("Photo", "data:image/png;base64,AAAA", type: CardType.IMAGE);

        await scope.Collections.CreateCardAsync(id, image);

        var e = Assert.Single(scope.Events.Published, e => e.Card is not null);
        Assert.DoesNotContain("data:", JsonSerializer.Serialize(e));
        Assert.True(e.ValueOmitted);
    }
}
