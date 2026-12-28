using System.Text.Json;
using DotNetCore.CAP;
using SaveApp.Contracts;
using SaveApp.Search.Cards;
using SaveApp.Users;

namespace SaveApp.Search.Events;

/// <summary>
/// Consumes <c>collections.events.v1</c>. An exception makes CAP retry the message. CAP creates one DI scope per
/// message, so the user set here is the user of this message's <see cref="Persistence.SearchDbContext"/>.
/// </summary>
public sealed class CardEventsSubscriber(IUserContext user, ICardIndex index) : ICapSubscribe
{
    public const string Topic = "collections.events.v1";

    /// <summary>CAP appends its version, so the Kafka consumer group is <c>search.v1</c>.</summary>
    public const string Group = "search";

    // JSON, not CollectionsEvent: an event type added later isn't in this build's enum, and CAP gives up at once
    // on a message it can't deserialize.
    [CapSubscribe(Topic, Group = Group)]
    public async Task HandleAsync(JsonElement message, CancellationToken cancellationToken)
    {
        try
        {
            await ApplyAsync(message, cancellationToken);
        }
        catch (OperationCanceledException e)
        {
            // CAP ignores this exception and marks the message Succeeded. HttpClient throws it on a timeout, so a slow
            // embedder (or a shutdown) would silently lose the event.
            throw new TimeoutException("Applying the event was canceled or timed out.", e);
        }
    }

    private Task ApplyAsync(JsonElement message, CancellationToken cancellationToken)
    {
        switch (message.GetProperty("type").GetString())
        {
            case nameof(CollectionsEventType.CARD_CREATED):
            case nameof(CollectionsEventType.CARD_UPDATED):
            case nameof(CollectionsEventType.CARD_MOVED):
                SetUser(message);
                return index.UpsertAsync(message.GetProperty("card"), Version(message), cancellationToken);

            case nameof(CollectionsEventType.CARD_DELETED):
                SetUser(message);
                return index.DeleteAsync(message.GetProperty("deleted").GetProperty("id").GetString()!, Version(message), cancellationToken);

            // Collection events (a deleted collection's cards each have their own CARD_DELETED) and types added later.
            default:
                return Task.CompletedTask;
        }
    }

    private void SetUser(JsonElement message) => user.Set(message.GetProperty("userId").GetString()!);

    private static long Version(JsonElement message) => message.GetProperty("version").GetInt64();
}
