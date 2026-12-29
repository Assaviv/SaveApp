using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using SaveApp.Suggest;
using SaveApp.Users;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // OpenTelemetry (ASP.NET Core, HttpClient, runtime) + health checks

// Enums travel by name, as contracts/ declares them.
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddCurrentUser(); // the request's user, from X-Profile

// The validator is source-generated ([OptionsValidator]) and also checks the nested Ollama options.
builder.Services.AddOptions<SuggestOptions>().BindConfiguration(SuggestOptions.Section).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<SuggestOptions>, SuggestOptionsValidator>();
builder.Services.AddHttpClient<OllamaCardSuggestService>();

var app = builder.Build();

app.UseUnauthorizedAs401(); // no X-Profile: 401, not a 500
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
