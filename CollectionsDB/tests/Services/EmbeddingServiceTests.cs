using System.Net;
using System.Text.Json;
using CollectionsDB.Services.Embeddings;
using CollectionsService.Tests.Support;
using Microsoft.Extensions.Configuration;

namespace CollectionsService.Tests.Services;

public class EmbeddingServiceTests
{
    private const string OneVector = """{"data":[{"embedding":[1.5,-2]}]}""";

    private static EmbeddingService Create(FakeHttpHandler handler, Dictionary<string, string?>? config = null) =>
        new(new HttpClient(handler), new ConfigurationBuilder().AddInMemoryCollection(config ?? []).Build());

    [Fact]
    public async Task Document_UsesTheSearchDocumentPrefix_AndTheDefaultEndpointAndModel()
    {
        var handler = FakeHttpHandler.Json(OneVector);

        var vector = await Create(handler).GetDocumentEmbeddingAsync("Dog: Rex");

        Assert.Equal([1.5f, -2f], vector);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://localhost:12434/engines/llama.cpp/v1/embeddings", request.RequestUri!.ToString());
        using var json = JsonDocument.Parse(body);
        Assert.Equal("ai/nomic-embed-text-v1.5", json.RootElement.GetProperty("model").GetString());
        Assert.Equal("search_document: Dog: Rex", json.RootElement.GetProperty("input").GetString());
    }

    [Fact]
    public async Task Query_UsesTheSearchQueryPrefix_AndConfiguredEndpointAndModel()
    {
        var handler = FakeHttpHandler.Json(OneVector);
        var service = Create(handler, new()
        {
            ["Embedding:Endpoint"] = "http://ollama:11434/v1/embeddings",
            ["Embedding:Model"] = "nomic-embed-text"
        });

        await service.GetQueryEmbeddingAsync("dogs");

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal("http://ollama:11434/v1/embeddings", request.RequestUri!.ToString());
        using var json = JsonDocument.Parse(body);
        Assert.Equal("nomic-embed-text", json.RootElement.GetProperty("model").GetString());
        Assert.Equal("search_query: dogs", json.RootElement.GetProperty("input").GetString());
    }

    [Fact]
    public async Task ErrorStatus_Throws()
    {
        var service = Create(FakeHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<HttpRequestException>(() => service.GetDocumentEmbeddingAsync("x"));
    }

    [Theory]
    [InlineData("""{"data":[]}""")]
    [InlineData("""{"data":[{}]}""")]
    [InlineData("{}")]
    public async Task NoVectorInTheResponse_Throws(string response)
    {
        var service = Create(FakeHttpHandler.Json(response));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetDocumentEmbeddingAsync("x"));
    }
}
