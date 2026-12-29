using System.Text.Json;
using CollectionsService.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Events;
using SaveApp.Search.Rag;

namespace SaveApp.Search.IntegrationTests.Support;

/// <summary>
/// SearchService's real Program.cs with a fake embedder and Ollama. Without <paramref name="kafka"/> the consumer is left
/// out: the HTTP tests apply the events themselves (<see cref="UserEmbeddings"/>).
/// </summary>
public sealed class SearchApi(string connectionString, FakeEmbeddingHandler embedder, string? kafka = null, HttpMessageHandler? ollama = null)
    : WebApplicationFactory<RAGController>
{
    public static readonly string[] AnswerTokens = ["Your dog is ", "Rex [1]."];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("SearchDB:ConnectionString", connectionString);
        builder.UseSetting("ConnectionStrings:kafka", kafka);
        builder.ConfigureTestServices(services =>
        {
            foreach (var hosted in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                         (d.ImplementationType == typeof(LlmWarmupService) ||
                          (kafka is null && d.ImplementationType == typeof(CardEventsConsumer)))).ToList())
            {
                services.Remove(hosted);
            }

            services.AddHttpClient<EmbeddingService>().ConfigurePrimaryHttpMessageHandler(() => embedder);
            services.AddHttpClient<OllamaCardAnswerService>().ConfigurePrimaryHttpMessageHandler(() => ollama ?? Ollama.ChatHandler(AnswerTokens));
        });
    }

    /// <summary>A client whose requests carry the gateway's X-Profile header for <paramref name="userId"/>.</summary>
    public HttpClient ClientFor(string userId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Profile", JsonSerializer.Serialize(new { id = userId, name = userId }));
        return client;
    }
}
