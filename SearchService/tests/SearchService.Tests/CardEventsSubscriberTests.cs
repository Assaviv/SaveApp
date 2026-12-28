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
    private readonly ICardIndex _index = Substitute.For<ICardIndex>();

    private Task HandleAsync(string json) =>
        new CardEventsSubscriber(_user, _index).HandleAsync(JsonDocument.Parse(json).RootElement, CancellationToken.None);

    [Theory]
    [InlineData("CARD_CREATED")]
    [InlineData("CARD_UPDATED")]
    [InlineData("CARD_MOVED")]
    public async Task CardChange_IsUpserted_AsTheEventsUser(string type)
    {
        await HandleAsync($$$"""{"type":"{{{type}}}","userId":"u1","version":7,"card":{"id":"c1"}}""");

        Received.InOrder(() =>
        {
            _user.Set("u1");
            _index.UpsertAsync(Arg.Is<JsonElement>(c => c.GetProperty("id").GetString() == "c1"), 7, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task CardDeleted_IsDeleted_AsTheEventsUser()
    {
        await HandleAsync("""{"type":"CARD_DELETED","userId":"u1","version":8,"deleted":{"kind":"CARD","id":"c1","collectionId":"x","version":8}}""");

        Received.InOrder(() =>
        {
            _user.Set("u1");
            _index.DeleteAsync("c1", 8, Arg.Any<CancellationToken>());
        });
    }

    [Theory]
    [InlineData("COLLECTION_CREATED")]
    [InlineData("COLLECTION_UPDATED")]
    [InlineData("COLLECTION_DELETED")]
    [InlineData("CARD_PINNED")]     // types added later
    [InlineData("SOMETHING_NEW")]
    public async Task OtherTypes_AreSkippedWithoutAnError(string type)
    {
        await HandleAsync($$"""{"type":"{{type}}"}""");

        Assert.Empty(_index.ReceivedCalls());
    }

    // CAP marks a message Succeeded when its handler throws OperationCanceledException.
    [Fact]
    public async Task ATimeout_IsRethrownAsAnErrorCapRetries()
    {
        _index.UpsertAsync(default, default, default).ThrowsAsyncForAnyArgs(new TaskCanceledException("HttpClient timeout"));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            HandleAsync("""{"type":"CARD_CREATED","userId":"u1","version":1,"card":{"id":"c1"}}"""));
    }
}
