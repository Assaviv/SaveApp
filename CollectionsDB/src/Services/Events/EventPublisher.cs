using CollectionsDB.Domain.Cards;
using CollectionsDB.Domain.Collections;
using CollectionsDB.Domain.Sync;
using CollectionsDB.Persistence;
using DotNetCore.CAP;
using DotNetCore.CAP.Kafka;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using SaveApp.Contracts;
using SaveApp.Users;

namespace CollectionsDB.Services.Events;

/// <summary>
/// Publishes events inside the repository's transaction. A write and its events commit or roll back together.
/// </summary>
public interface IEventPublisher
{
    /// <summary>The user whose change is published (the request's user).</summary>
    string UserId { get; }

    /// <summary>Starts the transaction the write and its events share.</summary>
    Task<IDbContextTransaction> BeginAsync();

    Task PublishAsync(CollectionsEvent e);
}

public static class EventPublisherExtensions
{
    public static Task PublishAsync(this IEventPublisher events, CollectionsEventType type, Collection collection) =>
        events.PublishAsync(CollectionsEventFactory.ForCollection(type, collection, events.UserId));

    public static Task PublishAsync(this IEventPublisher events, CollectionsEventType type, Card card) =>
        events.PublishAsync(CollectionsEventFactory.ForCard(type, card, events.UserId));

    public static Task PublishAsync(this IEventPublisher events, Tombstone tombstone) =>
        events.PublishAsync(CollectionsEventFactory.ForDeleted(tombstone, events.UserId));
}

/// <summary>
/// CAP: PublishAsync stores the event in collections.published within the transaction; CAP sends it to Kafka
/// after the commit (key = userId), and retries it if that fails.
/// </summary>
public sealed class CapEventPublisher(
    ICapPublisher cap,
    CollectionsDBContext db,
    ICurrentUser user,
    IOptions<EventsOptions> options) : IEventPublisher
{
    public string UserId => user.UserId;

    // Not async on purpose: CAP keeps the transaction in an AsyncLocal, and a value set inside an async method is
    // lost when it returns. PublishAsync would then store and send the event outside the transaction.
    public Task<IDbContextTransaction> BeginAsync() =>
        db.Database.BeginTransactionAsync(cap, autoCommit: false);

    public Task PublishAsync(CollectionsEvent e) =>
        cap.PublishAsync(options.Value.Topic, e, new Dictionary<string, string?> { [KafkaHeaders.KafkaKey] = e.UserId });
}
