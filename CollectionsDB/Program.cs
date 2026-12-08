using CollectionsDB.Api.Users;
using CollectionsDB.Application.Collections;
using CollectionsDB.Application.Rag;
using CollectionsDB.Application.Sync;
using CollectionsDB.Application.Users;
using CollectionsDB.Configuration;
using CollectionsDB.Persistence;
using CollectionsDB.Persistence.Repositories;
using CollectionsDB.Services.Embeddings;
using CollectionsDB.Api.Contracts.Search;
using Microsoft.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using CollectionsDB.Services.Llm;
using CollectionsDB.Services.Sync;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, runtime) + health checks

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
    options.MapType<SearchCardsRequest>(() => new OpenApiSchema { Type = JsonSchemaType.String }));
builder.Services.AddControllers();

builder.Services.Configure<CollectionsDBSettings>(builder.Configuration.GetSection("CollectionsDB"));

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
builder.Services.AddScoped<IUserContext>(sp => sp.GetRequiredService<CurrentUser>());

// Database: EF Core + Npgsql + pgvector
builder.Services.AddDbContext<CollectionsDBContext>((sp, options) =>
{
    var settings = sp.GetRequiredService<IOptions<CollectionsDBSettings>>().Value;
    options.UseNpgsql(settings.ConnectionString, o => o.UseVector());
});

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

    // Kept out of migrations so regenerating InitialCreate can't drop it; each file is idempotent.
    var assembly = typeof(Program).Assembly;
    foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Sql/")).Order())
    {
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        db.Database.ExecuteSqlRaw(reader.ReadToEnd());
    }
}

app.MapControllers();
app.MapHealthChecks("/health");

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// app.UseHttpsRedirection();

app.Run();
