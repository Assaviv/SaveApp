using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Sync;
using CollectionsDB.Services.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SaveApp.Contracts;
using SaveApp.Search.Cards;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Events;

namespace SaveApp.Search.IntegrationTests.Support;

/// <summary>
/// One user's index. Each event is built and serialized by CollectionsService's code, then handled by the real
/// subscriber with its own context, as CAP does per message.
/// </summary>
public sealed class UserIndex(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions EventOptions = CreateEventOptions();

    public string UserId { get; } = $"user-{Guid.NewGuid()}";
    public FakeEmbedder Embedder { get; } = new();

    public Task ApplyAsync(CollectionsEventType type, Card card, long version)
    {
        card.Version = version;
        return HandleAsync(CollectionsEventFactory.ForCard(type, card, UserId));
    }

    public Task DeleteAsync(string cardId, long version) => HandleAsync(CollectionsEventFactory.ForDeleted(
        new Tombstone { Kind = "card", EntityId = cardId, CollectionId = "collection", Version = version }, UserId));

    public async Task<IndexedCard?> FindAsync(string cardId)
    {
        var user = PostgresFixture.CreateUser();
        user.Set(UserId);
        await using var db = postgres.CreateContext(user);
        return await db.Cards.AsNoTracking().SingleOrDefaultAsync(c => c.CardId == cardId);
    }

    private async Task HandleAsync(CollectionsEvent e)
    {
        var user = PostgresFixture.CreateUser();
        await using var db = postgres.CreateContext(user);
        var embeddings = new EmbeddingService(new HttpClient(Embedder, disposeHandler: false), new ConfigurationBuilder().Build());
        await new CardEventsSubscriber(user, new CardIndex(db, user, embeddings))
            .HandleAsync(JsonSerializer.SerializeToElement(e, EventOptions), CancellationToken.None);
    }

    private static JsonSerializerOptions CreateEventOptions()
    {
        var options = new JsonSerializerOptions();
        EventJson.Configure(options);
        return options;
    }
}
