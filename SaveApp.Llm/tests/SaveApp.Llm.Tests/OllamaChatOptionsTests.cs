using System.Net;
using System.Text.Json;

namespace SaveApp.Llm.Tests;

public class OllamaChatOptionsTests
{
    [Fact]
    public void CreateRequest_CarriesModelAndGenerationOptions()
    {
        var options = new OllamaChatOptions { Model = "m" };

        var request = options.CreateRequest([], numPredict: 5, temperature: 0.1f, stop: ["x"]);

        Assert.Equal("m", request.Model);
        Assert.Equal(5, request.Options!.NumPredict);
        Assert.Equal(0.1f, request.Options.Temperature);
        Assert.Equal(["x"], request.Options.Stop!);
    }

    [Fact]
    public async Task SentRequest_LeavesContextSizeAndKeepAliveToTheServer()
    {
        // Even null or 0 would be wrong: 0 for keep_alive unloads the model. Absent means the server's OLLAMA_* values.
        var handler = new BodyHandler();
        var options = new OllamaChatOptions();
        var client = options.CreateClient(new HttpClient(handler));

        await foreach (var _ in client.ChatAsync(options.CreateRequest([], numPredict: 5), CancellationToken.None)) { }

        using var json = JsonDocument.Parse(handler.Body!);
        Assert.False(json.RootElement.TryGetProperty("keep_alive", out _));
        var sent = json.RootElement.GetProperty("options");
        Assert.False(sent.TryGetProperty("num_ctx", out _));
        Assert.Equal(5, sent.GetProperty("num_predict").GetInt32());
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

    private sealed class BodyHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"model":"m","message":{"role":"assistant","content":""},"done":true}""" + "\n"),
            };
        }
    }
}
