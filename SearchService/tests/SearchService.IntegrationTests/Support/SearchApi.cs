using System.Text.Json;
using CollectionsService.Tests.Support;
using DotNetCore.CAP;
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
/// out (stopping it without a Kafka takes over 30 s): the HTTP tests fill the index themselves (<see cref="UserIndex"/>).
/// </summary>
public sealed class SearchApi(string connectionString, FakeEmbedder embedder, string? kafka = null, HttpMessageHandler? ollama = null)
    : WebApplicationFactory<CardEventsSubscriber>
{
    public const int MaxTries = 5;

    public static readonly string[] AnswerTokens = ["Your dog is ", "Rex [1]."];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("SearchDB:ConnectionString", connectionString);
        builder.UseSetting("ConnectionStrings:kafka", kafka ?? "unused");
        builder.ConfigureTestServices(services =>
        {
            foreach (var hosted in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                         (d.ImplementationType == typeof(LlmWarmupService) || (kafka is null && IsCap(d)))).ToList())
            {
                services.Remove(hosted);
            }

            services.AddHttpClient<EmbeddingService>().ConfigurePrimaryHttpMessageHandler(() => embedder);
            services.AddHttpClient<OllamaCardAnswerService>().ConfigurePrimaryHttpMessageHandler(() => ollama ?? Ollama.ChatHandler(AnswerTokens));
            // CAP tries 3 times in a row, then a retry pass every FailedRetryInterval takes over. Short, so a test sees both.
            services.PostConfigure<CapOptions>(o =>
            {
                o.FailedRetryCount = MaxTries;
                o.FailedRetryInterval = 1;
                o.FallbackWindowLookbackSeconds = 1;
            });
        });
    }

    private static bool IsCap(ServiceDescriptor hosted) =>
        (hosted.ImplementationType?.Assembly ?? hosted.ImplementationFactory?.Method.Module.Assembly) == typeof(CapOptions).Assembly;

    /// <summary>A client whose requests carry the gateway's X-Profile header for <paramref name="userId"/>.</summary>
    public HttpClient ClientFor(string userId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Profile", JsonSerializer.Serialize(new { id = userId, name = userId }));
        return client;
    }
}
