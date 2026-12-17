using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Persistence;
using CollectionsService.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Persistence;

/// <summary>The outbox triggers (outbox.sql) and the delete events of the tombstone functions (sync_versioning.sql).</summary>
[Collection(PostgresCollection.Name)]
public class OutboxTests(PostgresFixture fixture)
{
    private sealed record Row(long Id, string Type, string EntityId, long Version, JsonElement Payload, bool ValueOmitted, string PayloadText);

    private async Task<List<Row>> OutboxAsync(string userId)
    {
        await using var connection = new NpgsqlConnection(fixture.ServiceConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT id, type, entity_id, version, payload::text, value_omitted FROM collections.outbox WHERE user_id = $1 ORDER BY id",
            connection);
        command.Parameters.Add(new NpgsqlParameter { Value = userId });
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Row>();
        while (await reader.ReadAsync())
        {
            var text = reader.GetString(4);
            rows.Add(new Row(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3),
                JsonDocument.Parse(text).RootElement, reader.GetBoolean(5), text));
        }
        return rows;
    }

    private static Card WithValue(Card card, string json)
    {
        card.Value = JsonDocument.Parse(json).RootElement;
        return card;
    }

    [Fact]
    public async Task EveryWrite_WritesOneEvent_WithItsTypeEntityAndVersion()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        var other = Data.Collection();
        var card = Data.Card("Dog", "Rex", rank: "a0");
        var moved = Data.Card("Cat", "Tom", rank: "a1");

        await scope.Collections.CreateCollectionAsync(collection);                          // v1
        await scope.Collections.CreateCollectionAsync(other);                               // v2
        await scope.Collections.CreateCardAsync(collection.Id, card);                       // v3
        await scope.Collections.CreateCardAsync(collection.Id, moved);                      // v4
        await scope.Collections.UpdateCardAsync(collection.Id, Data.Card("Dog", "Max", rank: "a0", id: card.Id)); // v5
        await scope.Collections.MoveCardAsync(card.Id, collection.Id, "a2");                // v6: reorder
        await scope.Collections.MoveCardAsync(moved.Id, other.Id, "a0");                    // v7: move
        await scope.Collections.UpdateCollectionAsync(collection.Id, "Renamed", "", "🐕");  // v8
        await scope.Collections.DeleteCardAsync(other.Id, moved.Id);                        // v9

        var rows = await OutboxAsync(scope.UserId);

        Assert.Equal(
            [
                ("COLLECTION_CREATED", collection.Id, 1L), ("COLLECTION_CREATED", other.Id, 2L),
                ("CARD_CREATED", card.Id, 3L), ("CARD_CREATED", moved.Id, 4L), ("CARD_UPDATED", card.Id, 5L),
                ("CARD_MOVED", card.Id, 6L), ("CARD_MOVED", moved.Id, 7L), ("COLLECTION_UPDATED", collection.Id, 8L),
                ("CARD_DELETED", moved.Id, 9L),
            ],
            rows.Select(r => (r.Type, r.EntityId, r.Version)));
        Assert.Equal(other.Id, rows[6].Payload.GetProperty("collectionId").GetString()); // the card after the move
    }

    [Fact]
    public async Task DeletingACollection_WritesACardDeletedPerCard_BeforeTheCollectionDeleted()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        var cards = new[] { Data.Card("a", "1", rank: "a0"), Data.Card("b", "2", rank: "a1"), Data.Card("c", "3", rank: "a2") };
        foreach (var card in cards) await scope.Collections.CreateCardAsync(collection.Id, card);

        await scope.Collections.RemoveCollectionAsync(collection.Id);

        var deletes = (await OutboxAsync(scope.UserId)).Where(r => r.Type.EndsWith("_DELETED")).ToList();
        Assert.Equal(4, deletes.Count);
        var collectionDeleted = Assert.Single(deletes, r => r.Type == "COLLECTION_DELETED");
        Assert.Equal(collection.Id, collectionDeleted.EntityId);
        var cardDeletes = deletes.Where(r => r.Type == "CARD_DELETED").ToList();
        Assert.Equal(cards.Select(c => c.Id).Order(), cardDeletes.Select(r => r.EntityId).Order());
        Assert.All(cardDeletes, r => Assert.True(r.Version < collectionDeleted.Version));
        Assert.All(cardDeletes, r => Assert.Equal(collection.Id, r.Payload.GetProperty("collectionId").GetString()));

        // Each delete has the version of its tombstone, which is what GET api/Sync/changes returns as deleted[].version.
        var tombstones = await scope.Db.Tombstones.ToDictionaryAsync(t => t.EntityId, t => t.Version);
        Assert.All(deletes, r => Assert.Equal(tombstones[r.EntityId], r.Version));
    }

    [Fact]
    public async Task Versions_StrictlyIncreaseWithId_PerUser()
    {
        await using var first = fixture.As(Data.NewUser());
        await using var second = fixture.As(Data.NewUser());
        var a = Data.Collection();
        var b = Data.Collection();
        await first.Collections.CreateCollectionAsync(a);
        await second.Collections.CreateCollectionAsync(b);
        await first.Collections.CreateCardAsync(a.Id, Data.Card("x", "1"));
        await second.Collections.CreateCardAsync(b.Id, Data.Card("y", "2"));
        await first.Collections.RemoveCollectionAsync(a.Id);

        foreach (var user in new[] { first.UserId, second.UserId })
        {
            var versions = (await OutboxAsync(user)).Select(r => r.Version).ToList();
            Assert.NotEmpty(versions);
            Assert.True(versions.Zip(versions.Skip(1)).All(p => p.First < p.Second), string.Join(",", versions));
        }
    }

    [Fact]
    public async Task MediaAndHugeValues_AreLeftOut_AndFlagged()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        var image = Data.Card("photo", "data:image/png;base64,AAAA", type: CardType.IMAGE);
        var link = Data.Card("link", "https://example.com/a.png", type: CardType.IMAGE);
        var audio = WithValue(Data.Card("Song", "", type: CardType.AUDIO),
            """{"src":"data:audio/mpeg;base64,AAAA","artist":"Artist","cover":"data:image/jpeg;base64,BBBB"}""");
        var audioLink = WithValue(Data.Card("Song 2", "", type: CardType.AUDIO), """{"src":"https://example.com/a.mp3"}""");
        var story = Data.Card("story", new string('x', 300 * 1024), type: CardType.STORY);
        foreach (var card in new[] { image, link, audio, audioLink, story })
            await scope.Collections.CreateCardAsync(collection.Id, card);

        var rows = (await OutboxAsync(scope.UserId)).Where(r => r.Type == "CARD_CREATED").ToDictionary(r => r.EntityId);
        Assert.DoesNotContain(rows.Values, r => r.PayloadText.Contains("data:"));

        Assert.True(rows[image.Id].ValueOmitted);
        Assert.Equal(JsonValueKind.Null, rows[image.Id].Payload.GetProperty("value").ValueKind);
        Assert.False(rows[link.Id].ValueOmitted);
        Assert.Equal("https://example.com/a.png", rows[link.Id].Payload.GetProperty("value").GetString());
        Assert.True(rows[audio.Id].ValueOmitted);
        Assert.Equal("""{"artist": "Artist"}""", rows[audio.Id].Payload.GetProperty("value").GetRawText());
        Assert.False(rows[audioLink.Id].ValueOmitted);
        Assert.Equal("https://example.com/a.mp3", rows[audioLink.Id].Payload.GetProperty("value").GetProperty("src").GetString());
        Assert.True(rows[story.Id].ValueOmitted);
        Assert.Equal(JsonValueKind.Null, rows[story.Id].Payload.GetProperty("value").ValueKind);
    }

    [Fact]
    public async Task Payloads_HaveExactlyTheContractKeys_AndDeserialize()
    {
        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection(title: "Pets");
        var card = Data.Card("Dog", "Rex");
        await scope.Collections.CreateCollectionAsync(collection);
        await scope.Collections.CreateCardAsync(collection.Id, card);
        await scope.Collections.DeleteCardAsync(collection.Id, card.Id);
        await scope.Collections.RemoveCollectionAsync(collection.Id);
        var rows = await OutboxAsync(scope.UserId);
        static string[] Keys(Row row) => [.. row.Payload.EnumerateObject().Select(p => p.Name).Order()];

        var collectionRow = rows.Single(r => r.Type == "COLLECTION_CREATED");
        Assert.Equal(["createdAt", "description", "emoji", "id", "kind", "ordinal", "title", "updatedAt", "version"], Keys(collectionRow));
        var metadata = collectionRow.Payload.Deserialize<CollectionMetadataResponse>(ApiFactory.Json)!;
        Assert.Equal((collection.Id, "Pets", CollectionKind.NORMAL, 1L), (metadata.Id, metadata.Title, metadata.Kind, metadata.Version));
        Assert.True(metadata.Ordinal > 0);
        Assert.NotNull(metadata.CreatedAt);

        var cardRow = rows.Single(r => r.Type == "CARD_CREATED");
        Assert.Equal(["cardType", "collectionId", "createdAt", "id", "isArchived", "isFavorite", "key", "rank", "updatedAt", "value", "version"], Keys(cardRow));
        var response = cardRow.Payload.Deserialize<CardResponse>(ApiFactory.Json)!;
        Assert.Equal((card.Id, collection.Id, "Dog", CardType.KEY_VALUE, "a0", 2L),
            (response.Id, response.CollectionId, response.Key, response.CardType, response.Rank, response.Version));
        Assert.Equal("Rex", cardRow.Payload.GetProperty("value").GetString());
        Assert.NotNull(response.UpdatedAt);

        var cardDeleted = rows.Single(r => r.Type == "CARD_DELETED");
        Assert.Equal(["collectionId", "id", "kind", "version"], Keys(cardDeleted));
        var deleted = cardDeleted.Payload.Deserialize<DeletedResponse>(ApiFactory.Json)!;
        Assert.Equal((TombstoneKind.CARD, card.Id, collection.Id, 3L), (deleted.Kind, deleted.Id, deleted.CollectionId, deleted.Version));

        var collectionDeleted = rows.Single(r => r.Type == "COLLECTION_DELETED").Payload.Deserialize<DeletedResponse>(ApiFactory.Json)!;
        Assert.Equal((TombstoneKind.COLLECTION, collection.Id, (string?)null, 4L),
            (collectionDeleted.Kind, collectionDeleted.Id, collectionDeleted.CollectionId, collectionDeleted.Version));
    }

    [Fact]
    public async Task RolledBackTransaction_LeavesNoEvent()
    {
        await using var scope = fixture.As(Data.NewUser());
        await using (var transaction = await scope.Db.Database.BeginTransactionAsync())
        {
            await scope.Collections.CreateCollectionAsync(Data.Collection());
            await transaction.RollbackAsync();
        }

        Assert.Empty(await OutboxAsync(scope.UserId));
    }

    [Fact]
    public async Task Scripts_AreIdempotent_ASecondRunKeepsOneEventPerWrite()
    {
        await using (var migrator = fixture.CreateContext("migrator")) migrator.Database.ApplySqlScripts();

        await using var scope = fixture.As(Data.NewUser());
        var collection = Data.Collection();
        await scope.Collections.CreateCollectionAsync(collection);
        await scope.Collections.RemoveCollectionAsync(collection.Id);

        Assert.Equal(["COLLECTION_CREATED", "COLLECTION_DELETED"], (await OutboxAsync(scope.UserId)).Select(r => r.Type));
    }
}
