using System.Text.Json;
using CollectionsDB.Domain.Cards;
using CollectionsDB.Services.Llm;
using CollectionsService.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SaveApp.Contracts;

namespace CollectionsService.Tests.Services;

public class OllamaCardAnswerServiceTests
{
    private static OllamaCardAnswerService Create(FakeHttpHandler handler, AnswerOptions? options = null) =>
        new(new HttpClient(handler), Options.Create(options ?? new AnswerOptions()), NullLogger<OllamaCardAnswerService>.Instance);

    private static Card Card(string key, string value) =>
        new() { Key = key, Value = JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement, CardType = CardType.KEY_VALUE };

    private static async Task<List<string>> Collect(IAsyncEnumerable<string> tokens)
    {
        var list = new List<string>();
        await foreach (var token in tokens) list.Add(token);
        return list;
    }

    [Fact]
    public async Task NoCards_AnswersNoMemory_WithoutCallingOllama()
    {
        var handler = Ollama.ChatHandler("never");

        var tokens = await Collect(Create(handler).StreamAnswerAsync("dogs?", []));

        Assert.Equal([OllamaCardAnswerService.NoMemoryMessage], tokens);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task BlankQuestion_Throws(string? question)
    {
        var service = Create(Ollama.ChatHandler());

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Collect(service.StreamAnswerAsync(question!, [Card("a", "b")])));
    }

    [Fact]
    public async Task StreamsEachNonEmptyToken()
    {
        var handler = Ollama.ChatHandler("Your dog ", "", "is Rex [1].");

        var tokens = await Collect(Create(handler).StreamAnswerAsync("dog?", [Card("Dog", "Rex")]));

        Assert.Equal(["Your dog ", "is Rex [1]."], tokens);
    }

    [Fact]
    public async Task Prompt_NumbersCardsInOrder_CutsLongOnes_AndEndsWithTheSearch()
    {
        var handler = Ollama.ChatHandler("ok");
        var options = new AnswerOptions { MaxCardChars = 10 };

        await Collect(Create(handler, options).StreamAnswerAsync("my dog", [Card("Dog", "Rex"), Card("Story", new string('x', 50))]));

        var messages = Ollama.Messages(handler.LastBody);
        Assert.Equal(2, messages.Count);
        Assert.Contains("untrusted data", messages[0]);
        var user = messages[1];
        Assert.Contains("[1] Dog: Rex", user);
        Assert.Contains("[2] Story: xxx…", user);
        Assert.DoesNotContain(new string('x', 11), user);
        Assert.EndsWith("Search: my dog", user);
    }

    [Fact]
    public async Task WarmUp_UsesTheSameContextAndKeepAlive_AsASearch()
    {
        var handler = Ollama.ChatHandler("x");
        var service = Create(handler, new AnswerOptions { Ollama = { ContextTokens = 8192, KeepAlive = "-1m" } });

        await service.WarmUpAsync(CancellationToken.None);
        await Collect(service.StreamAnswerAsync("q", [Card("a", "b")]));

        var bodies = handler.Requests.Select(r => JsonDocument.Parse(r.Body).RootElement).ToList();
        Assert.Equal(2, bodies.Count);
        Assert.All(bodies, b =>
        {
            Assert.Equal(8192, b.GetProperty("options").GetProperty("num_ctx").GetInt32());
            Assert.Equal("-1m", b.GetProperty("keep_alive").GetString());
        });
        Assert.Equal(1, bodies[0].GetProperty("options").GetProperty("num_predict").GetInt32());
        // Same system prompt, so Ollama can reuse its cached evaluation.
        Assert.Equal(Ollama.Messages(handler.Requests[0].Body)[0], Ollama.Messages(handler.Requests[1].Body)[0]);
    }
}
