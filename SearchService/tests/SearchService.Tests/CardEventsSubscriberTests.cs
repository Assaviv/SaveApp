using System.Text.Json;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using SaveApp.Search.Cards;
using SaveApp.Search.Events;
using SaveApp.Users;

namespace SaveApp.Search.Tests;

public class CardEventsSubscriberTests
{
    private readonly IUserContext _user = Substitute.For<IUserContext>();
    private readonly ICardEmbedder _embedder = Substitute.For<ICardEmbedder>();

    private Task HandleAsync(string json) =>
        new CardEventsSubscriber(_user, _embedder).HandleAsync(JsonDocument.Parse(json).RootElement, CancellationToken.None);

    [Theory]
    [InlineData("CARD_CREATED")]
    [InlineData("CARD_UPDATED")]
    [InlineData("CARD_MOVED")]
    public async Task CardChange_IsEmbedded_AsTheEventsUser(string type)
    {
        await HandleAsync($$$"""{"type":"{{{type}}}","userId":"u1","version":7,"card":{"id":"c1"}}""");

        Received.InOrder(() =>
        {
            _user.Set("u1");
            _embedder.EmbedAsync(Arg.Is<JsonElement>(c => c.GetProperty("id").GetString() == "c1"), 7, Arg.Any<CancellationToken>());
        });
    }

    [Theory]
    [InlineData("CARD_DELETED")]    // the foreign key deletes the vector
    [InlineData("COLLECTION_CREATED")]
    [InlineData("COLLECTION_UPDATED")]
    [InlineData("COLLECTION_DELETED")]
    [InlineData("CARD_PINNED")]     // types added later
    [InlineData("SOMETHING_NEW")]
    public async Task OtherTypes_AreSkippedWithoutAnError(string type)
    {
        await HandleAsync($$"""{"type":"{{type}}"}""");

        Assert.Empty(_embedder.ReceivedCalls());
    }

    // CAP marks a message Succeeded when its handler throws OperationCanceledException.
    [Fact]
    public async Task ATimeout_IsRethrownAsAnErrorCapRetries()
    {
        _embedder.EmbedAsync(default, default, default).ThrowsAsyncForAnyArgs(new TaskCanceledException("HttpClient timeout"));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            HandleAsync("""{"type":"CARD_CREATED","userId":"u1","version":1,"card":{"id":"c1"}}"""));
    }
}
