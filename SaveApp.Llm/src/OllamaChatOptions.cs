using System.ComponentModel.DataAnnotations;
using OllamaSharp;
using OllamaSharp.Models;
using OllamaSharp.Models.Chat;

namespace SaveApp.Llm;

/// <summary>
/// The Ollama server and model one LLM service talks to. Each service binds its own copy
/// (<c>Answer:Ollama</c> in SearchService, <c>Suggest:Ollama</c> in CollectionsService), so each can run against a different server.
/// Services that share one Ollama server must use the same <see cref="Model"/>, <see cref="ContextTokens"/>
/// and <see cref="KeepAlive"/>: Ollama reloads the model (~30 s on a CPU-only host) whenever they differ.
/// </summary>
public sealed class OllamaChatOptions
{
    [Required, Url]
    public string Endpoint { get; set; } = "http://localhost:11434";

    [Required]
    public string Model { get; set; } = "qwen3:4b-instruct-2507-q4_K_M";

    /// <summary>num_ctx sent with every request. Ollama's default today.</summary>
    [Range(512, 131072)]
    public int ContextTokens { get; set; } = 4096;

    /// <summary>
    /// How long Ollama keeps the model loaded after a request. A negative duration means "forever";
    /// it needs a unit, because Ollama rejects the bare string "-1" with a 400.
    /// </summary>
    [Required]
    public string KeepAlive { get; set; } = "-1m";

    /// <summary>HTTP timeout for one request, generation included.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    public OllamaApiClient CreateClient(HttpClient httpClient)
    {
        httpClient.BaseAddress = new Uri(Endpoint);
        httpClient.Timeout = Timeout;
        return new OllamaApiClient(httpClient) { SelectedModel = Model };
    }

    /// <summary>A chat request carrying this server's model, num_ctx and keep-alive.</summary>
    public ChatRequest CreateRequest(IEnumerable<Message> messages, int numPredict, float? temperature = null, string[]? stop = null) =>
        new()
        {
            Model = Model,
            Think = false,
            KeepAlive = KeepAlive,
            Messages = messages.ToList(),
            Options = new RequestOptions
            {
                NumCtx = ContextTokens,
                NumPredict = numPredict,
                Temperature = temperature,
                Stop = stop,
            },
        };
}
