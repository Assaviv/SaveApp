using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SaveApp.Search.IntegrationTests.Support;

/// <summary>
/// Stands in for the embeddings endpoint with a deterministic bag-of-words vector (768 dims, like nomic-embed-text):
/// texts that share words are close, texts that share none are orthogonal (cosine distance 1). The nomic prefix
/// (<c>search_document: </c> / <c>search_query: </c>) is dropped, so a query matches the cards it names.
/// </summary>
public sealed partial class FakeEmbeddingHandler : HttpMessageHandler
{
    public const int Dimensions = 768;

    public List<string> Texts { get; } = [];

    /// <summary>Runs before each answer, with the text: a test can wait or throw here.</summary>
    public Func<string, Task> BeforeAnswer { get; set; } = _ => Task.CompletedTask;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var input = body.RootElement.GetProperty("input").GetString()!;
        lock (Texts) Texts.Add(input);
        await BeforeAnswer(input);
        var vector = Embed(input);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { data = new[] { new { embedding = vector } } })
        };
    }

    public static float[] Embed(string text)
    {
        text = Prefix().Replace(text, "");
        var vector = new float[Dimensions];
        foreach (Match word in Word().Matches(text.ToLowerInvariant()))
            vector[Bucket(word.Value)] += 1;
        if (vector.All(v => v == 0)) vector[0] = 1; // cosine needs a non-zero vector
        return vector;
    }

    // FNV-1a: stable across runs, unlike string.GetHashCode.
    private static int Bucket(string word)
    {
        var hash = 2166136261u;
        foreach (var c in word) hash = (hash ^ c) * 16777619u;
        return (int)(hash % Dimensions);
    }

    [GeneratedRegex("^search_(document|query): ")]
    private static partial Regex Prefix();

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex Word();
}
