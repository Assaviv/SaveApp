using System.Text.Json.Serialization;
using Npgsql;
using SaveApp.Analytics.Application;
using SaveApp.Analytics.Persistence;
using SaveApp.Users;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, runtime) + health checks

// Enums travel by name, as contracts/ declares them.
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// The request's user from X-Profile (SaveApp.Users); the repository hands it to Postgres as app.user_id.
builder.Services.AddCurrentUser();

// The analytics_service login: it may read CollectionsService's collections_read views, nothing else of it.
builder.Services.AddSingleton(sp => NpgsqlDataSource.Create(
    sp.GetRequiredService<IConfiguration>()["AnalyticsDB:ConnectionString"]
    ?? throw new InvalidOperationException("AnalyticsDB:ConnectionString is not set.")));

builder.Services.AddScoped<IAnalyticsRepository, NpgsqlAnalyticsRepository>();
builder.Services.AddScoped<IAnalyticsService, AnalyticsService>();
builder.Services.AddSingleton(TimeProvider.System);

var app = builder.Build();

app.UseUnauthorizedAs401(); // no X-Profile: 401, not a 500
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
