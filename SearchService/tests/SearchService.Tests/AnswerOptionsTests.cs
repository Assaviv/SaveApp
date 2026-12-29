using SaveApp.Llm;
using SaveApp.Search.Rag;

namespace SaveApp.Search.Tests;

public class AnswerOptionsTests
{
    [Fact]
    public void Defaults_AreValid() => Assert.True(new AnswerOptionsValidator().Validate(null, new AnswerOptions()).Succeeded);

    [Fact]
    public void Defaults_KeepTheSharedModel()
    {
        // Answers (SearchService) and suggestions (SuggestService) use one Ollama server by default: a different
        // model here would make it load a second one.
        Assert.Equal(new OllamaChatOptions().Model, new AnswerOptions().Ollama.Model);
    }

    [Fact]
    public void Answer_MaxCardCharsOutOfRange_Fails()
    {
        var result = new AnswerOptionsValidator().Validate(null, new AnswerOptions { MaxCardChars = 0 });

        Assert.True(result.Failed);
        Assert.Contains("MaxCardChars", result.FailureMessage);
    }

    [Theory]
    [InlineData("not a url", "00:00:30")]
    [InlineData("http://localhost:11434", "00:00:00")]
    [InlineData("http://localhost:11434", "02:00:00")]
    public void NestedOllamaOptions_AreValidated(string endpoint, string timeout)
    {
        var ollama = new OllamaChatOptions { Endpoint = endpoint, Timeout = TimeSpan.Parse(timeout) };

        Assert.True(new AnswerOptionsValidator().Validate(null, new AnswerOptions { Ollama = ollama }).Failed);
    }
}
