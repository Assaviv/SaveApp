using System.Text.Json.Serialization;
using CollectionsDB.Application.Collections;
using CollectionsDB.Application.Rag;
using CollectionsDB.Application.Sync;
using CollectionsDB.Configuration;
using CollectionsDB.Persistence;
using CollectionsDB.Persistence.Repositories;
using CollectionsDB.Services.Embeddings;
using CollectionsDB.Services.Events;
using DotNetCore.CAP;
using DotNetCore.CAP.Persistence;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using CollectionsDB.Services.Llm;
using CollectionsDB.Services.Sync;
using SaveApp.Users;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, runtime) + health checks

// Enums travel by name, as contracts/ declares them.
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.Configure<CollectionsDBSettings>(builder.Configuration.GetSection("CollectionsDB"));

// The request's user from X-Profile (SaveApp.Users); the query filters scope every EF query to it.
builder.Services.AddCurrentUser();

// Database: EF Core + Npgsql + pgvector
builder.Services.AddDbContext<CollectionsDBContext>((sp, options) =>
{
    var settings = sp.GetRequiredService<IOptions<CollectionsDBSettings>>().Value;
    options.UseNpgsql(settings.ConnectionString, o => o
        .UseVector()
        .MigrationsHistoryTable("__EFMigrationsHistory", CollectionsDBContext.Schema));
});

// Event outbox (CAP): each repository write stores its event in the same transaction; CAP sends it to Kafka
// after the commit and retries it. Settings and the retry policy: context/feature-specs/06-event-outbox/01-cap-outbox.md
builder.Services.AddOptions<EventsOptions>().BindConfiguration(EventsOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<EventsOptions>, EventsOptionsValidator>();
var events = builder.Configuration.GetSection(EventsOptions.Section).Get<EventsOptions>() ?? new EventsOptions();
builder.Services.AddCap(x =>
{
    x.UseEntityFramework<CollectionsDBContext>(o => o.Schema = CollectionsDBContext.Schema); // the service can't create schemas
    x.UseKafka(k =>
    {
        k.Servers = builder.Configuration.GetConnectionString("kafka")!;
        k.MainConfig["acks"] = "all";
        k.MainConfig["enable.idempotence"] = "true";
        k.MainConfig["compression.type"] = "lz4";
        k.MainConfig["message.max.bytes"] = events.MaxMessageBytes.ToString(); // the topic gets the same limit
        k.MainConfig["message.timeout.ms"] = (events.SendTimeoutSeconds * 1000).ToString();
    });
    x.EnablePublishParallelSend = true;                // without it every commit waits for Kafka (~30 s each while it is down)
    x.FailedRetryInterval = events.RetryIntervalSeconds;
    x.FailedRetryCount = events.RetryCount;
    x.FailedMessageExpiredAfter = events.FailedExpirySeconds;
    EventJson.Configure(x.JsonSerializerOptions);
    x.FailedThresholdCallback = failed => failed.ServiceProvider.GetRequiredService<EventMetrics>().OnGaveUp(failed);
});
builder.Services.Replace(ServiceDescriptor.Singleton<IStorageInitializer, OwnedSchemaStorageInitializer>());
builder.Services.AddScoped<IEventPublisher, CapEventPublisher>();
builder.Services.AddHostedService<KafkaTopicInitializer>();
builder.Services.AddSingleton<EventMetrics>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<EventMetrics>());
builder.Services.ConfigureOpenTelemetryMeterProvider(m => m.AddMeter(EventMetrics.MeterName));
builder.Services.ConfigureOpenTelemetryTracerProvider(t => t.AddCapInstrumentation()); // request → publish → Kafka in one trace

builder.Services.AddScoped<ICollectionsRepository, EfCollectionsRepository>();
builder.Services.AddScoped<ICollectionsService, CollectionsService>();
builder.Services.AddScoped<IRagService, RagService>();
builder.Services.AddScoped<ISyncRepository, EfSyncRepository>();
builder.Services.AddScoped<ISyncService, SyncService>();

builder.Services.AddHttpClient<EmbeddingService>();
// Each LLM service has its own config section (Answer, Suggest), so either can move to another Ollama server.
// Validators are source-generated ([OptionsValidator]) and also check the nested Ollama options.
builder.Services.AddOptions<AnswerOptions>().BindConfiguration(AnswerOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AnswerOptions>, AnswerOptionsValidator>();
builder.Services.AddOptions<SuggestOptions>().BindConfiguration(SuggestOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<SuggestOptions>, SuggestOptionsValidator>();
builder.Services.AddHttpClient<OllamaCardAnswerService>();
builder.Services.AddHttpClient<OllamaCardSuggestService>();
builder.Services.AddHostedService<LlmWarmupService>();
builder.Services.AddHostedService<TombstonePurgeService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CollectionsDBContext>();
    db.Database.Migrate();
    db.Database.ApplySqlScripts();
}

app.UseUnauthorizedAs401(); // no X-Profile: 401, not a 500
app.MapControllers();
app.MapHealthChecks("/health");

if (app.Environment.IsDevelopment())
{
    // The docs are the contract itself: Swagger UI reads contracts/collections-api.yaml (copied to the output by the csproj).
    var contentTypes = new FileExtensionContentTypeProvider { Mappings = { [".yaml"] = "application/yaml" } };
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "contracts")),
        RequestPath = "/contracts",
        ContentTypeProvider = contentTypes
    });
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/contracts/collections-api.yaml", "CollectionsService"));
}

// app.UseHttpsRedirection();

app.Run();
