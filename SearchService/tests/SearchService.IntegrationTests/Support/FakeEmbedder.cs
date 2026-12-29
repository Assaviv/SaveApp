using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SaveApp.Search.IntegrationTests.Support;

/// <summary>
/// The embeddings endpoint: the texts it was asked for, a hook to fail or wait, and deterministic bag-of-words vectors
/// (768 dims, like nomic-embed-text). Texts that share words are close; texts that share none have cosine distance 1. The
/// nomic prefix (<c>search_document: </c> / <c>search_query: </c>) is dropped, so a query matches the cards it names.
/// </summary>
public sealed partial class FakeEmbedder : HttpMessageHandler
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
            Content = JsonContent.Create(new { data = new[] { new { embedding = Embed(input) } } })
        };
    }

    public static float[] Embed(string text)
    {
        text = Prefix().Replace(text, "");
        var vector = new float[768];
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
        return (int)(hash % 768);
    }

    [GeneratedRegex("^search_(document|query): ")]
    private static partial Regex Prefix();

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex Word();
}
