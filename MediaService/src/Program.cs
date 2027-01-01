using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SaveApp.Media;
using SaveApp.Media.Files;
using SaveApp.Media.Persistence;
using SaveApp.Users;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, runtime) + health checks

// The contract's optional fields are left out, not null.
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);

// The request's user (X-Profile); the query filter scopes every EF query to it.
builder.Services.AddCurrentUser();

builder.Services.AddDbContext<MediaDbContext>((sp, options) => options.UseNpgsql(
    sp.GetRequiredService<IConfiguration>()["MediaDB:ConnectionString"]
        ?? throw new InvalidOperationException("MediaDB:ConnectionString is not set."),
    o => o.MigrationsHistoryTable("__EFMigrationsHistory", MediaDbContext.Schema)));

builder.Services.AddOptions<MediaOptions>().BindConfiguration(MediaOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<MediaOptions>, MediaOptionsValidator>();
builder.Services.AddSingleton<FileStore>();
builder.Services.AddScoped<MediaFiles>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<MediaDbContext>().Database.Migrate();
    await scope.ServiceProvider.GetRequiredService<FileStore>().CreateBucketAsync();
}

app.UseUnauthorizedAs401(); // no X-Profile: 401, not a 500
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
