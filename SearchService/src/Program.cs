using System.Text.Encodings.Web;
using Confluent.Kafka;
using DotNetCore.CAP;
using DotNetCore.CAP.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using SaveApp.Search;
using SaveApp.Search.Cards;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Events;
using SaveApp.Search.Persistence;
using SaveApp.Search.Rag;
using SaveApp.Users;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, runtime) + health checks

builder.Services.AddOptions<SearchOptions>().BindConfiguration(SearchOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<SearchOptions>, SearchOptionsValidator>();

builder.Services.AddControllers();

// The request's user (X-Profile), or the event's user, set by the consumer; the query filter scopes every EF query to it.
builder.Services.AddCurrentUser();

builder.Services.AddDbContext<SearchDbContext>((sp, options) => options.UseNpgsql(
    sp.GetRequiredService<IConfiguration>()["SearchDB:ConnectionString"]
        ?? throw new InvalidOperationException("SearchDB:ConnectionString is not set."),
    o => o.UseVector().MigrationsHistoryTable("__EFMigrationsHistory", SearchDbContext.Schema)));

// Kafka consumer (CAP): stores each message in search.received, runs CardEventsSubscriber, retries it when it throws.
builder.Services.AddCap(x =>
{
    x.UseEntityFramework<SearchDbContext>(o => o.Schema = SearchDbContext.Schema);
    x.UseKafka(k =>
    {
        k.Servers = builder.Configuration.GetConnectionString("kafka")!;
        k.MainConfig["auto.offset.reset"] = "earliest"; // a new consumer group reads everything Kafka still has
        // CAP's consumer loop ends for good on any error not listed here, while the service still looks healthy.
        k.RetriableErrorCodes.Add(ErrorCode.UnknownTopicOrPart);    // the topic isn't created yet
        k.RetriableErrorCodes.Add(ErrorCode.Local_MaxPollExceeded); // a handler took over 5 minutes
    });
    // The outbox's policy (CollectionsService, Events:*): 1440 × 60 s ≈ 1 day of retries, then Failed, kept for 90 days.
    x.FailedRetryInterval = 60;
    x.FailedRetryCount = 1440;
    x.FailedMessageExpiredAfter = 90 * 24 * 3600;
    // One retry pass at a time. Without it CAP starts one every minute, even while the last still waits for a slow embedder.
    x.UseStorageLock = true;
    x.JsonSerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping; // Hebrew as letters in search.received
    x.FailedThresholdCallback = failed => failed.ServiceProvider.GetRequiredService<EventMetrics>().OnGaveUp(failed);
});
builder.Services.Replace(ServiceDescriptor.Singleton<IStorageInitializer, OwnedSchemaStorageInitializer>());
builder.Services.AddScoped<CardEventsSubscriber>();
builder.Services.AddSingleton<EventMetrics>();
builder.Services.ConfigureOpenTelemetryMeterProvider(m => m.AddMeter(EventMetrics.MeterName));
builder.Services.ConfigureOpenTelemetryTracerProvider(t => t.AddCapInstrumentation()); // request → Kafka → embedding in one trace

builder.Services.AddScoped<ICardIndex, CardIndex>();
// CAP tries a message 3 times in a row on the consumer thread, and Kafka drops a consumer that is busy for 5 minutes.
builder.Services.AddHttpClient<EmbeddingService>(c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddHostedService<TombstonePurgeService>();

builder.Services.AddOptions<AnswerOptions>().BindConfiguration(AnswerOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AnswerOptions>, AnswerOptionsValidator>();
builder.Services.AddHttpClient<OllamaCardAnswerService>();
builder.Services.AddScoped<IRagService, RagService>();
builder.Services.AddHostedService<LlmWarmupService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<SearchDbContext>().Database.Migrate();
}

app.UseUnauthorizedAs401(); // no X-Profile: 401, not a 500
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
