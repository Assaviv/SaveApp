using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using SaveApp.Search.Embeddings;
using SaveApp.Search.Events;
using SaveApp.Search.Persistence;
using SaveApp.Search.Rag;
using SaveApp.Users;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, runtime) + health checks

builder.Services.AddControllers();

// The request's user (X-Profile), or the event's user, set by CardEmbedder; the query filter scopes every EF query to it.
builder.Services.AddCurrentUser();

builder.Services.AddDbContext<SearchDbContext>((sp, options) => options.UseNpgsql(
    sp.GetRequiredService<IConfiguration>()["SearchDB:ConnectionString"]
        ?? throw new InvalidOperationException("SearchDB:ConnectionString is not set."),
    o => o.UseVector().MigrationsHistoryTable("__EFMigrationsHistory", SearchDbContext.Schema)));

// The consumer handles one card at a time, so a slow one holds up the next for at most this long.
builder.Services.AddHttpClient<EmbeddingService>(c => c.Timeout = TimeSpan.FromSeconds(30));

builder.Services.AddScoped<CardEmbedder>();
builder.Services.AddSingleton<EventMetrics>();
builder.Services.ConfigureOpenTelemetryMeterProvider(m => m.AddMeter(EventMetrics.MeterName));
builder.Services.AddHostedService<CardEventsConsumer>();

builder.Services.AddOptions<AnswerOptions>().BindConfiguration(AnswerOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AnswerOptions>, AnswerOptionsValidator>();
builder.Services.AddHttpClient<OllamaCardAnswerService>();
builder.Services.AddScoped<CardSearch>();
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
