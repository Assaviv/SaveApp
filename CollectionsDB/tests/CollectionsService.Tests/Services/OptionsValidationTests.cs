using CollectionsDB.Services.Llm;
using SaveApp.Llm;

namespace CollectionsService.Tests.Services;

public class OptionsValidationTests
{
    [Fact]
    public void Defaults_AreValid()
    {
        Assert.True(new SuggestOptionsValidator().Validate(null, new SuggestOptions()).Succeeded);
    }

    [Fact]
    public void Defaults_KeepTheSharedModelSettings()
    {
        // SearchService's answers use the same Ollama server, so a difference here would make Ollama reload the model between them.
        var shared = new OllamaChatOptions();
        var suggest = new SuggestOptions().Ollama;

        Assert.Equal(shared.Model, suggest.Model);
        Assert.Equal(shared.ContextTokens, suggest.ContextTokens);
        Assert.Equal(shared.KeepAlive, suggest.KeepAlive);
        Assert.Equal(TimeSpan.FromSeconds(30), suggest.Timeout);
    }

    [Theory]
    [InlineData("not a url", 4096, "00:00:30")]
    [InlineData("http://localhost:11434", 100, "00:00:30")]
    [InlineData("http://localhost:11434", 4096, "00:00:00")]
    [InlineData("http://localhost:11434", 4096, "02:00:00")]
    public void NestedOllamaOptions_AreValidated(string endpoint, int contextTokens, string timeout)
    {
        var ollama = new OllamaChatOptions { Endpoint = endpoint, ContextTokens = contextTokens, Timeout = TimeSpan.Parse(timeout) };

        Assert.True(new SuggestOptionsValidator().Validate(null, new SuggestOptions { Ollama = ollama }).Failed);
    }

    [Theory]
    [InlineData(nameof(SuggestOptions.MaxValueChars), 4001)]
    [InlineData(nameof(SuggestOptions.MaxExamples), 11)]
    [InlineData(nameof(SuggestOptions.MaxKeyChars), 0)]
    public void Suggest_LimitsOutOfRange_Fail(string property, int value)
    {
        var options = new SuggestOptions();
        typeof(SuggestOptions).GetProperty(property)!.SetValue(options, value);

        var result = new SuggestOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(property, result.FailureMessage);
    }
}
