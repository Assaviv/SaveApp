using System.Text.Json.Serialization;
using Npgsql;
using SaveApp.Analytics.Api;
using SaveApp.Analytics.Application;
using SaveApp.Analytics.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, runtime) + health checks

// Enums travel by name, as contracts/ declares them.
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

// The analytics_service login: it may read CollectionsService's collections_read views, nothing else of it.
builder.Services.AddSingleton(sp => NpgsqlDataSource.Create(
    sp.GetRequiredService<IConfiguration>()["AnalyticsDB:ConnectionString"]
    ?? throw new InvalidOperationException("AnalyticsDB:ConnectionString is not set.")));

builder.Services.AddScoped<IAnalyticsRepository, NpgsqlAnalyticsRepository>();
builder.Services.AddScoped<IAnalyticsService, AnalyticsService>();
builder.Services.AddSingleton(TimeProvider.System);

var app = builder.Build();

app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
