using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Sync;
using CollectionsDB.Services.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SaveApp.Contracts;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Events;

namespace SaveApp.Search.IntegrationTests.Support;

/// <summary>One user's vectors. Each event is built and serialized by CollectionsService's code, then applied with its own context.</summary>
public sealed class UserEmbeddings(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions EventOptions = CreateEventOptions();

    public string UserId { get; } = $"user-{Guid.NewGuid()}";
    public FakeEmbeddingHandler Embedder { get; } = new();

    public Task ApplyAsync(CollectionsEventType type, Card card, long version)
    {
        card.Version = version;
        return ApplyAsync(CollectionsEventFactory.ForCard(type, card, UserId));
    }

    public Task DeleteAsync(string cardId, long version) => ApplyAsync(CollectionsEventFactory.ForDeleted(
        new Tombstone { Kind = "card", EntityId = cardId, CollectionId = "collection", Version = version }, UserId));

    public async Task<CardEmbedding?> FindAsync(string cardId)
    {
        var user = PostgresFixture.CreateUser();
        user.Set(UserId);
        await using var db = postgres.CreateContext(user);
        return await db.CardEmbeddings.AsNoTracking().SingleOrDefaultAsync(c => c.CardId == cardId);
    }

    private async Task ApplyAsync(CollectionsEvent e)
    {
        var user = PostgresFixture.CreateUser();
        await using var db = postgres.CreateContext(user);
        var embeddings = new EmbeddingService(new HttpClient(Embedder, disposeHandler: false), new ConfigurationBuilder().Build());
        await new CardEmbedder(db, user, embeddings).ApplyAsync(JsonSerializer.SerializeToElement(e, EventOptions), CancellationToken.None);
    }

    private static JsonSerializerOptions CreateEventOptions()
    {
        var options = new JsonSerializerOptions();
        EventJson.Configure(options);
        return options;
    }
}
