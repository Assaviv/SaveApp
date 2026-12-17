using System.Net.Http.Json;
using CollectionsService.IntegrationTests.Support;
using SaveApp.Contracts;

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
