using System.Net.Http.Json;
using CollectionsDB.Services.Events;
using CollectionsService.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using SaveApp.Contracts;
using SaveApp.Users;

namespace CollectionsService.IntegrationTests.Api;

/// <summary>
/// Real CAP through Program.cs. Kafka is unreachable (ApiFactory), so every event stays in collections.published:
/// stored in the write's transaction, never sent, waiting for the retry processor.
/// </summary>
[Collection(PostgresCollection.Name)]
public class EventOutboxApiTests(PostgresFixture fixture)
{
    [Fact]
    public async Task AWrite_StoresItsEvent_InCapsTable_ForTheTopic_KeyedByTheUser()
    {
        var user = Data.NewUser();
        var client = fixture.Api.ClientFor(user);
        var id = Data.NewId();

        var response = await client.PostAsJsonAsync("api/Collections",
            new CreateCollectionRequest { Id = id, Title = "Pets", Description = "", Emoji = "🐶" }, ApiFactory.Json);
        response.EnsureSuccessStatusCode();

        Assert.Equal(1L, await fixture.ScalarAsync<long>(
            """
            SELECT count(*) FROM collections.published
            WHERE "Name" = 'collections.events.v1' AND "StatusName" <> 'Succeeded'
              AND "Content"::jsonb -> 'Headers' ->> 'cap-kafka-key' = $1
              AND "Content"::jsonb -> 'Value' ->> 'type' = 'COLLECTION_CREATED'
              AND "Content"::jsonb -> 'Value' -> 'collection' ->> 'id' = $2
            """, user, id));
    }

    // The real publisher, not RecordingEventPublisher: an event must share the transaction, or it survives a rollback.
    [Fact]
    public async Task AnEvent_IsStoredOnlyIfItsTransactionCommits()
    {
        var user = Data.NewUser();
        using var scope = fixture.Api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IUserContext>().Set(user);
        var events = scope.ServiceProvider.GetRequiredService<IEventPublisher>();
        var e = new CollectionsEvent { EventId = Guid.NewGuid(), Type = CollectionsEventType.CARD_DELETED, UserId = user, Version = 1 };
        Task<long> Stored() => fixture.ScalarAsync<long>(
            """SELECT count(*) FROM collections.published WHERE "Content"::jsonb -> 'Headers' ->> 'cap-kafka-key' = $1""", user);

        await using (var tx = await events.BeginAsync())
        {
            await events.PublishAsync(e);
            await tx.RollbackAsync();
        }
        Assert.Equal(0L, await Stored());

        await using (var tx = await events.BeginAsync())
        {
            await events.PublishAsync(e);
            Assert.Equal(0L, await Stored());               // not visible (or sent) before the commit
            await tx.CommitAsync();
        }
        Assert.Equal(1L, await Stored());
    }

    [Fact]
    public async Task ANoOpReplay_StoresNoSecondEvent()
    {
        var user = Data.NewUser();
        var client = fixture.Api.ClientFor(user);
        var request = new CreateCollectionRequest { Id = Data.NewId(), Title = "Pets", Description = "", Emoji = "🐶" };

        (await client.PostAsJsonAsync("api/Collections", request, ApiFactory.Json)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("api/Collections", request, ApiFactory.Json)).EnsureSuccessStatusCode();

        Assert.Equal(1L, await fixture.ScalarAsync<long>(
            """SELECT count(*) FROM collections.published WHERE "Content"::jsonb -> 'Headers' ->> 'cap-kafka-key' = $1""", user));
    }
}
