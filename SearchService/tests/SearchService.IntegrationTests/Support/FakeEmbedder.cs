using System.Net.Http.Json;
using System.Text.Json;
using CollectionsService.IntegrationTests.Support;

namespace SaveApp.Search.IntegrationTests.Support;

/// <summary>The embeddings endpoint: deterministic vectors, the texts it was asked for, and a hook to fail or wait.</summary>
public sealed class FakeEmbedder : HttpMessageHandler
{
    public List<string> Texts { get; } = [];

    /// <summary>Runs before each answer.</summary>
    public Func<Task> BeforeAnswer { get; set; } = () => Task.CompletedTask;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var input = body.RootElement.GetProperty("input").GetString()!;
        lock (Texts) Texts.Add(input);
        await BeforeAnswer();
        return new HttpResponseMessage
        {
            Content = JsonContent.Create(new { data = new[] { new { embedding = FakeEmbeddingHandler.Embed(input) } } })
        };
    }
}
