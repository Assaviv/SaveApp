using CollectionsDB.Controllers;
using CollectionsDB.Services.Llm;
using CollectionsService.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Api;

public class SuggestControllerTests
{
    private readonly SuggestOptions _options = new();

    private SuggestController Create(FakeHttpHandler handler, CancellationToken aborted = default)
    {
        var options = Options.Create(_options);
        var service = new OllamaCardSuggestService(new HttpClient(handler), options, NullLogger<OllamaCardSuggestService>.Instance);
        return new SuggestController(service, options, NullLogger<SuggestController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestAborted = aborted } }
        };
    }

    private static SuggestRequest Request(string? value = "My favorite p", string? key = "Pet", CardType type = CardType.KEY_VALUE) =>
        new() { CardType = type, Key = key, Value = value };

    [Theory]
    [InlineData(CardType.IMAGE)]
    [InlineData(CardType.AUDIO)]
    [InlineData(CardType.CHECKBOX)]
    public async Task UnsupportedCardType_Is400(CardType type)
    {
        var handler = Ollama.ChatHandler("x");

        var result = await Create(handler).Suggest(Request(type: type));

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" ", "")]
    public async Task BlankKeyAndValue_Is400(string? key, string? value)
    {
        var result = await Create(Ollama.ChatHandler("x")).Suggest(Request(value, key));

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Theory]
    [InlineData("line one\nline two")]
    [InlineData("line one\r")]
    public async Task MultiParagraphValue_Is400(string value)
    {
        var result = await Create(Ollama.ChatHandler("x")).Suggest(Request(value));

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task ValueLongerThanTheLimit_Is400_ButAtTheLimitIsAccepted()
    {
        _options.MaxValueChars = 10;

        var tooLong = await Create(Ollama.ChatHandler("x")).Suggest(Request(new string('a', 11)));
        var atLimit = await Create(Ollama.ChatHandler("x")).Suggest(Request(new string('a', 10)));

        Assert.IsType<BadRequestObjectResult>(tooLong.Result);
        Assert.NotNull(atLimit.Value);
    }

    [Fact]
    public async Task KeyOnly_IsEnough()
    {
        var result = await Create(Ollama.ChatHandler("A good dog.")).Suggest(Request(value: null));

        Assert.Equal("A good dog.", result.Value!.Text);
    }

    [Fact]
    public async Task ReturnsTheContinuation()
    {
        var result = await Create(Ollama.ChatHandler("pet is a dog")).Suggest(Request(type: CardType.STORY));

        Assert.Equal("et is a dog", result.Value!.Text);
    }

    [Fact]
    public async Task CollectionContext_IsCutToTheLimits_NotRejected()
    {
        _options.MaxExamples = 2;
        _options.MaxExampleChars = 5;
        _options.MaxTitleChars = 4;
        _options.MaxKeyChars = 3;
        var handler = Ollama.ChatHandler("x");
        var request = Request(key: "LongKey");
        request.Collection = new SuggestCollectionContext
        {
            Title = "Animals",
            Examples =
            [
                new SuggestExample { Key = "Dog", Value = "Rex the very good boy" },
                new SuggestExample { Key = "Cat", Value = "Tom" },
                new SuggestExample { Key = "Third", Value = "dropped" },
            ]
        };

        var result = await Create(handler).Suggest(request);

        Assert.NotNull(result.Value);
        var prompt = Ollama.Messages(handler.LastBody)[1];
        Assert.Contains("Title: Anim…", prompt);
        Assert.Contains("Card: Dog: Rex t…", prompt);
        Assert.Contains("Card: Cat: Tom", prompt);
        Assert.DoesNotContain("Third", prompt);
        Assert.Contains("Key: Lon…", prompt);
    }

    [Fact]
    public async Task OllamaDown_Is503()
    {
        var result = await Create(FakeHttpHandler.Throwing(new HttpRequestException("refused"))).Suggest(Request());

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsType<StatusCodeResult>(result.Result).StatusCode);
    }

    [Fact]
    public async Task OllamaTimeout_Is503()
    {
        var result = await Create(FakeHttpHandler.Throwing(new TaskCanceledException("timeout"))).Suggest(Request());

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsType<StatusCodeResult>(result.Result).StatusCode);
    }

    [Fact]
    public async Task ClientAborted_ReturnsNothing()
    {
        using var aborted = new CancellationTokenSource();
        aborted.Cancel();

        var result = await Create(FakeHttpHandler.Throwing(new InvalidOperationException("cut stream")), aborted.Token)
            .Suggest(Request());

        Assert.IsType<EmptyResult>(result.Result);
    }
}
