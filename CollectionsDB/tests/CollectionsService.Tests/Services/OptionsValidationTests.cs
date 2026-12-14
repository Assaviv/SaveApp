using CollectionsDB.Services.Llm;

namespace CollectionsService.Tests.Services;

public class OptionsValidationTests
{
    [Fact]
    public void Defaults_AreValid()
    {
        Assert.True(new AnswerOptionsValidator().Validate(null, new AnswerOptions()).Succeeded);
        Assert.True(new SuggestOptionsValidator().Validate(null, new SuggestOptions()).Succeeded);
    }

    [Fact]
    public void Defaults_KeepAnswerAndSuggestOnOneLoadedModel()
    {
        // Same Ollama server, so a difference here would make Ollama reload the model between them.
        var answer = new AnswerOptions().Ollama;
        var suggest = new SuggestOptions().Ollama;

        Assert.Equal(answer.Model, suggest.Model);
        Assert.Equal(answer.ContextTokens, suggest.ContextTokens);
        Assert.Equal(answer.KeepAlive, suggest.KeepAlive);
        Assert.Equal(TimeSpan.FromSeconds(30), suggest.Timeout);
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

    [Fact]
    public void CreateRequest_CarriesModelContextAndKeepAlive()
    {
        var options = new OllamaChatOptions { Model = "m", ContextTokens = 1024, KeepAlive = "10m" };

        var request = options.CreateRequest([], numPredict: 5, temperature: 0.1f, stop: ["x"]);

        Assert.Equal("m", request.Model);
        Assert.Equal("10m", request.KeepAlive);
        Assert.Equal(1024, request.Options!.NumCtx);
        Assert.Equal(5, request.Options.NumPredict);
        Assert.Equal(0.1f, request.Options.Temperature);
        Assert.Equal(["x"], request.Options.Stop!);
    }

    [Fact]
    public void CreateClient_SetsBaseAddressTimeoutAndModel()
    {
        var options = new OllamaChatOptions { Endpoint = "http://ollama:11434", Model = "m", Timeout = TimeSpan.FromSeconds(7) };
        var http = new HttpClient();

        var client = options.CreateClient(http);

        Assert.Equal(new Uri("http://ollama:11434"), http.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(7), http.Timeout);
        Assert.Equal("m", client.SelectedModel);
    }
}
