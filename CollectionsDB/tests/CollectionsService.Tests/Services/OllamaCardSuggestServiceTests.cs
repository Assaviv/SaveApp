using System.Text.Json;
using CollectionsDB.Services.Llm;
using CollectionsService.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CollectionsService.Tests.Services;

public class OllamaCardSuggestServiceTests
{
    [Theory]
    // Empty value: the whole output, trimmed and unquoted.
    [InlineData("\"A loyal dog.\"  ", "", "A loyal dog.")]
    [InlineData("  A loyal dog.", "", "A loyal dog.")]
    // The model echoed the typed text: keep only the continuation.
    [InlineData("My favorite pet is a dog", "My favorite p", "et is a dog")]
    [InlineData("my FAVORITE pet", "My favorite p", "et")]
    // The model restarted the half-typed last word.
    [InlineData("pet is a dog", "My favorite p", "et is a dog")]
    // A real continuation is kept as is, leading space included.
    [InlineData(" is a dog", "My favorite pet", " is a dog")]
    // Typed text ends with a space: no last word to strip.
    [InlineData("pet", "My favorite ", "pet")]
    public void Clean_ReturnsOnlyTheTextToAppend(string output, string typed, string expected)
    {
        Assert.Equal(expected, OllamaCardSuggestService.Clean(output, typed));
    }

    private static OllamaCardSuggestService Create(FakeHttpHandler handler, SuggestOptions? options = null) =>
        new(new HttpClient(handler), Options.Create(options ?? new SuggestOptions()), NullLogger<OllamaCardSuggestService>.Instance);

    [Fact]
    public async Task Suggest_JoinsTheStream_AndCleansIt()
    {
        var handler = Ollama.ChatHandler("My favorite ", "pet is ", "a dog\"");

        var text = await Create(handler).SuggestAsync("My favorite p", "Pet", null, null, [], CancellationToken.None);

        Assert.Equal("et is a dog", text);
    }

    [Fact]
    public async Task Suggest_SendsModelContextAndStop_FromSuggestOptions()
    {
        var handler = Ollama.ChatHandler("x");
        var options = new SuggestOptions { Ollama = { Model = "m:1", ContextTokens = 2048, KeepAlive = "5m" } };

        await Create(handler, options).SuggestAsync("a", "k", null, null, [], CancellationToken.None);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.EndsWith("api/chat", request.RequestUri!.AbsolutePath);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("m:1", root.GetProperty("model").GetString());
        Assert.Equal("5m", root.GetProperty("keep_alive").GetString());
        Assert.Equal(2048, root.GetProperty("options").GetProperty("num_ctx").GetInt32());
        Assert.Equal(24, root.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal("\n", root.GetProperty("options").GetProperty("stop")[0].GetString());
    }

    [Fact]
    public async Task Suggest_PutsCollectionContextFirst_AndTheTypedTextLast()
    {
        var handler = Ollama.ChatHandler("x");

        await Create(handler).SuggestAsync(
            "Typed", "Key", "Pets", "My animals", [("Dog", "Rex"), ("Cat", "Tom")], CancellationToken.None);

        var user = Ollama.Messages(handler.LastBody)[1];
        Assert.Contains("<collection>", user);
        Assert.Contains("Title: Pets", user);
        Assert.Contains("About: My animals", user);
        Assert.Contains("Card: Dog: Rex", user);
        Assert.Contains("Card: Cat: Tom", user);
        Assert.Contains("Key: Key", user);
        Assert.EndsWith("Typed so far: \"Typed", user);
    }

    [Fact]
    public async Task Suggest_NoCollectionContext_OmitsTheCollectionBlock()
    {
        var handler = Ollama.ChatHandler("x");

        await Create(handler).SuggestAsync("Typed", "Key", " ", null, [], CancellationToken.None);

        Assert.DoesNotContain("<collection>", Ollama.Messages(handler.LastBody)[1]);
    }
}
