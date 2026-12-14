using System.Text.Json;
using System.Text.Json.Serialization;
using CollectionsDB.Controllers;
using CollectionsDB.Services.Embeddings;
using CollectionsDB.Services.Llm;
using CollectionsDB.Services.Sync;
using CollectionsService.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CollectionsService.IntegrationTests.Support;

/// <summary>
/// The real Program.cs (startup migrations included) against the test container, as <c>collections_service</c>.
/// Embeddings and Ollama are fakes; the LLM warm-up and tombstone purge background jobs are removed.
/// </summary>
public sealed class ApiFactory(string connectionString) : WebApplicationFactory<CollectionsController>
{
    /// <summary>What the fake Ollama answers every RAG question with.</summary>
    public static readonly string[] AnswerTokens = ["Your dog is ", "Rex [1]."];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("CollectionsDB:ConnectionString", connectionString);
        builder.ConfigureTestServices(services =>
        {
            foreach (var hosted in services
                         .Where(d => d.ServiceType == typeof(IHostedService) &&
                                     (d.ImplementationType == typeof(LlmWarmupService) ||
                                      d.ImplementationType == typeof(TombstonePurgeService)))
                         .ToList())
            {
                services.Remove(hosted);
            }

            services.AddHttpClient<EmbeddingService>().ConfigurePrimaryHttpMessageHandler(() => new FakeEmbeddingHandler());
            services.AddHttpClient<OllamaCardAnswerService>().ConfigurePrimaryHttpMessageHandler(() => Ollama.ChatHandler(AnswerTokens));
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
