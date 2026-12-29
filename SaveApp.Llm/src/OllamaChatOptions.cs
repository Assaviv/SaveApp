using System.ComponentModel.DataAnnotations;
using OllamaSharp;
using OllamaSharp.Models;
using OllamaSharp.Models.Chat;

namespace SaveApp.Llm;

/// <summary>
/// The Ollama server and model one LLM service talks to. Each service binds its own copy
/// (<c>Answer:Ollama</c>, <c>Suggest:Ollama</c>), so each can run against a different server.
/// Services that share one Ollama server should use the same <see cref="Model"/>, so it loads only one.
/// Context size and keep-alive belong to the server (<c>OLLAMA_CONTEXT_LENGTH</c>, <c>OLLAMA_KEEP_ALIVE</c>) and
/// are never sent: a request with another context size makes Ollama reload the model (~30 s on a CPU-only host).
/// </summary>
public sealed class OllamaChatOptions
{
    [Required, Url]
    public string Endpoint { get; set; } = "http://localhost:11434";

    [Required]
    public string Model { get; set; } = "qwen3:4b-instruct-2507-q4_K_M";

    /// <summary>HTTP timeout for one request, generation included.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    public OllamaApiClient CreateClient(HttpClient httpClient)
    {
        httpClient.BaseAddress = new Uri(Endpoint);
        httpClient.Timeout = Timeout;
        return new OllamaApiClient(httpClient) { SelectedModel = Model };
    }

    /// <summary>A chat request for this server's model.</summary>
    public ChatRequest CreateRequest(IEnumerable<Message> messages, int numPredict, float? temperature = null, string[]? stop = null) =>
        new()
        {
            Model = Model,
            Think = false,
            Messages = messages.ToList(),
            Options = new RequestOptions
            {
                NumPredict = numPredict,
                Temperature = temperature,
                Stop = stop,
            },
        };
}
