namespace SaveApp.Llm.Tests;

public class OllamaChatOptionsTests
{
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
