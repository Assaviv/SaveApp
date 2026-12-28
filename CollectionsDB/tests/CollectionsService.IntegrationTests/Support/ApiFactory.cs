using System.Text.Json;
using System.Text.Json.Serialization;
using CollectionsDB.Controllers;
using CollectionsDB.Services.Embeddings;
using CollectionsDB.Services.Events;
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
/// Embeddings and Ollama are fakes; the LLM warm-up, tombstone purge and Kafka topic background jobs are removed.
/// Kafka is unreachable on purpose: CAP keeps every event in collections.published, which is what the tests check.
/// Pass <paramref name="kafka"/> and <paramref name="topic"/> to run against a real one (KafkaTests).
/// </summary>
public sealed class ApiFactory(string connectionString, string? kafka = null, string? topic = null) : WebApplicationFactory<CollectionsController>
{
    /// <summary>What the fake Ollama answers every RAG question with.</summary>
    public static readonly string[] AnswerTokens = ["Your dog is ", "Rex [1]."];

    /// <summary>Nothing listens there, so CAP's sends fail fast and the events stay stored.</summary>
    public const string UnreachableKafka = "127.0.0.1:1";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("CollectionsDB:ConnectionString", connectionString);
        builder.UseSetting("ConnectionStrings:kafka", kafka ?? UnreachableKafka);
        if (topic is not null) builder.UseSetting("Events:Topic", topic);
        builder.UseSetting("Events:SendTimeoutSeconds", kafka is null ? "1" : "10"); // unreachable: noticed after 1 s, not 30
        builder.UseSetting("Events:RetryCount", "2");            // so a test can see an event give up
        builder.ConfigureTestServices(services =>
        {
            foreach (var hosted in services
                         .Where(d => d.ServiceType == typeof(IHostedService) &&
                                     (d.ImplementationType == typeof(LlmWarmupService) ||
                                      d.ImplementationType == typeof(TombstonePurgeService) ||
                                      (kafka is null && d.ImplementationType == typeof(KafkaTopicInitializer))))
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
