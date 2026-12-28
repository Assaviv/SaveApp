using SaveApp.Llm;
using SaveApp.Search.Rag;

namespace SaveApp.Search.Tests;

public class AnswerOptionsTests
{
    [Fact]
    public void Defaults_AreValid() => Assert.True(new AnswerOptionsValidator().Validate(null, new AnswerOptions()).Succeeded);

    [Fact]
    public void Defaults_KeepTheSharedModelSettings()
    {
        // Answers (SearchService) and suggestions (CollectionsService) use one Ollama server by default: a difference
        // here would make it reload the model between them.
        var shared = new OllamaChatOptions();
        var ollama = new AnswerOptions().Ollama;

        Assert.Equal((shared.Model, shared.ContextTokens, shared.KeepAlive), (ollama.Model, ollama.ContextTokens, ollama.KeepAlive));
    }

    [Fact]
    public void Answer_MaxCardCharsOutOfRange_Fails()
    {
        var result = new AnswerOptionsValidator().Validate(null, new AnswerOptions { MaxCardChars = 0 });

        Assert.True(result.Failed);
        Assert.Contains("MaxCardChars", result.FailureMessage);
    }

    [Theory]
    [InlineData("not a url", 4096, "00:00:30")]
    [InlineData("http://localhost:11434", 100, "00:00:30")]
    [InlineData("http://localhost:11434", 4096, "00:00:00")]
    [InlineData("http://localhost:11434", 4096, "02:00:00")]
    public void NestedOllamaOptions_AreValidated(string endpoint, int contextTokens, string timeout)
    {
        var ollama = new OllamaChatOptions { Endpoint = endpoint, ContextTokens = contextTokens, Timeout = TimeSpan.Parse(timeout) };

        Assert.True(new AnswerOptionsValidator().Validate(null, new AnswerOptions { Ollama = ollama }).Failed);
    }
}
