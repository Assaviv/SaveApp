using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var configMap = builder.Configuration.GetSection("App");
var isSecure = configMap.GetValue<bool>("AuthenticationEnabled").ToString().ToLower();
var isPersistent = configMap.GetValue<bool>("IsPersistent");


// DATABSASES: postgres, shared by every backend service.
// Each service logs in as its own role and owns only its own schema; Postgres/init creates the roles
// and schemas (fresh volume only). Services get each other's data through their APIs.
// No special characters, so the password needs no escaping in the connection string.
var collectionsServicePassword = builder.AddParameter("collections-service-password",
    new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
var analyticsServicePassword = builder.AddParameter("analytics-service-password",
    new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
var searchServicePassword = builder.AddParameter("search-service-password",
    new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);

var postgres = builder.AddPostgres("postgres")
    .WithImageRegistry(null)
    .WithImage("postgres-vector")
    .WithImageTag("latest")
    .WithInitFiles("./Postgres/init")
    .WithEnvironment("COLLECTIONS_SERVICE_PASSWORD", collectionsServicePassword)
    .WithEnvironment("ANALYTICS_SERVICE_PASSWORD", analyticsServicePassword)
    .WithEnvironment("SEARCH_SERVICE_PASSWORD", searchServicePassword)
    .WithPgAdmin();

var collectionsDb = postgres.AddDatabase("collections");
// The service's own least-privilege login, not the superuser (so no WithReference(collectionsDb)).
var collectionsServiceConnection = ReferenceExpression.Create(
    $"Host={postgres.Resource.Host};Port={postgres.Resource.Port};Database={collectionsDb.Resource.DatabaseName};Username=collections_service;Password={collectionsServicePassword}");
// AnalyticsService's login: it can read CollectionsService's collections_read views only (Postgres/init/20-analytics.sh).
var analyticsServiceConnection = ReferenceExpression.Create(
    $"Host={postgres.Resource.Host};Port={postgres.Resource.Port};Database={collectionsDb.Resource.DatabaseName};Username=analytics_service;Password={analyticsServicePassword}");
// SearchService's login: its own schema only (Postgres/init/30-search.sh). Its data comes from Kafka.
var searchServiceConnection = ReferenceExpression.Create(
    $"Host={postgres.Resource.Host};Port={postgres.Resource.Port};Database={collectionsDb.Resource.DatabaseName};Username=search_service;Password={searchServicePassword}");


// MODELS: nomic-embed-text + answer model
// The server is a CPU-only laptop: keep both models loaded (reloading one costs ~30 s and
// thrashes the disk), and run one request at a time so only one KV cache is allocated.
var ollama = builder.AddOllama("ollama")
    .WithDataVolume()
    .WithLifetime(ContainerLifetime.Persistent)
    .WithEnvironment("OLLAMA_KEEP_ALIVE", "-1")
    .WithEnvironment("OLLAMA_MAX_LOADED_MODELS", "2")
    .WithEnvironment("OLLAMA_NUM_PARALLEL", "1");

var embeddingModel = ollama.AddModel("nomic-embed-text");
const string answerModelName = "qwen3:4b-instruct-2507-q4_K_M";
var answerModel = ollama.AddModel(answerModelName);


// EVENTS: Kafka for the event outbox (CAP in collections-service publishes collections.events.v1).
// The heap cap matters: this laptop also keeps two Ollama models loaded.
var kafka = builder.AddKafka("kafka")
    .WithKafkaUI()
    .WithEnvironment("KAFKA_HEAP_OPTS", "-Xmx512m -Xms256m");


// BACKEND: collections-service
var server = builder.AddDotnetProject("collections-service", "../CollectionsDB/src/CollectionsService.csproj")
    // Unproxied: Aspire's proxy doesn't pass a client abort on, so a dropped suggestion kept Ollama busy.
    .WithEndpoint("http", e => e.IsProxied = false)
    .WithEnvironment("CollectionsDB__ConnectionString", collectionsServiceConnection)
    // Suggest here and Answer (search-service) are configured separately, so either could move to its own Ollama. They share
    // one, so they also keep the default (equal) num_ctx and keep-alive: Ollama reloads the model when those differ.
    .WithEnvironment("Suggest__Ollama__Endpoint", ollama.GetEndpoint("http"))
    .WithEnvironment("Suggest__Ollama__Model", answerModelName)
    .WithReference(kafka)                    // ConnectionStrings__kafka
    .WaitFor(collectionsDb)
    .WaitFor(kafka)
    .WaitFor(answerModel)
    .WithHttpHealthCheck("/health")
    .WithExternalHttpEndpoints(); 


// BACKEND: analytics-service (GET api/Analytics/overview), on its launchSettings port 5057
var analytics = builder.AddDotnetProject("analytics-service", "../AnalyticsService/src/AnalyticsService.csproj")
    .WithEnvironment("AnalyticsDB__ConnectionString", analyticsServiceConnection)
    // CollectionsService creates the read views at its startup.
    .WaitFor(server)
    .WithHttpHealthCheck("/health");


// BACKEND: search-service (search index fed from Kafka, api/RAG), on its launchSettings port 5058
var search = builder.AddDotnetProject("search-service", "../SearchService/src/SearchService.csproj")
    // Unproxied, like collections-service: a closed chat must stop Ollama.
    .WithEndpoint("http", e => e.IsProxied = false)
    .WithEnvironment("SearchDB__ConnectionString", searchServiceConnection)
    .WithEnvironment("Embedding__Endpoint",
        ReferenceExpression.Create($"{ollama.GetEndpoint("http")}/v1/embeddings"))
    .WithEnvironment("Embedding__Model", "nomic-embed-text")
    .WithEnvironment("Answer__Ollama__Endpoint", ollama.GetEndpoint("http"))
    .WithEnvironment("Answer__Ollama__Model", answerModelName)
    .WithReference(kafka)                    // ConnectionStrings__kafka
    .WaitFor(collectionsDb)
    .WaitFor(kafka)
    // Start only once both models are pulled, so the warm-up and the first search find them.
    .WaitFor(embeddingModel)
    .WaitFor(answerModel)
    // CollectionsService creates the events topic.
    .WaitFor(server)
    .WithHttpHealthCheck("/health");


// SECURITY: Keycloak
var keycloakLocal = configMap["KeycloakUrl"];
var keycloakPublic = configMap["KeycloakPublicUrl"];
var realm = configMap["Realm"];

var allowedIssuers = string.Join(",",
    $"{keycloakLocal}/realms/{realm}",
    $"{keycloakPublic}/realms/{realm}");

var keycloak = builder.AddKeycloak("keycloak", 8443)
    .WithEnvironment("KC_HOSTNAME_STRICT", "false")
    .WithEnvironment("KC_PROXY_HEADERS", "xforwarded")
    .WithRealmImport("./Realms")
    .WithKeycloakTelemetry();

var gateway = builder.AddExecutable("gateway", "./gradlew", "../SaveAppGateway", "bootRun")
    .WithHttpEndpoint(port: 8000, env: "SERVER_PORT", name: "http")
    .WithEnvironment("COLLECTIONS_DB_URL", server.GetEndpoint("http"))
    .WithEnvironment("ANALYTICS_SERVICE_URL", analytics.GetEndpoint("http"))
    .WithEnvironment("SEARCH_SERVICE_URL", search.GetEndpoint("http"))
    .WithEnvironment("APP_SECURITY_ENABLED", isSecure)
    .WithEnvironment("KEYCLOAK_ISSUER_URI", $"{keycloakLocal}/realms/{realm}")
    .WithEnvironment("KEYCLOAK_JWK_SET_URI", $"https://localhost:8443/realms/{realm}/protocol/openid-connect/certs")
    .WithEnvironment("APP_SECURITY_ALLOWED_ISSUERS", allowedIssuers)
    .WithEnvironment("SPRING_PROFILES_ACTIVE", "dev")
    .WithOtlpExporter() // picked up by the OpenTelemetry Java agent (see SaveAppGateway/build.gradle)
    // Java doesn't trust the dashboard's ASP.NET dev certificate; hand the agent Aspire's CA bundle (PEM).
    .WithCertificateTrustConfiguration(ctx =>
    {
        ctx.EnvironmentVariables["OTEL_EXPORTER_OTLP_CERTIFICATE"] = ctx.CertificateBundlePath;
        return Task.CompletedTask;
    })
    .WaitFor(keycloak);


// FRONTEND: SaveApp Mobile, SaveApp Desktop
builder.AddNxApp("SaveAppUI", "../SaveApp-UI")
    .WithNpm(install: false)
    .WithPackageManagerLaunch()
    .AddApp("save-app-web")
    .WithHttpsEndpoint(port: 4200, env: "PORT", isProxied: false)
    .WithExternalHttpEndpoints()
    .WithArgs("-c", "aspire");


// CONDITIONAL BUILD
if (isPersistent)
{
    postgres.WithVolume("collections-pgdata", "/var/lib/postgresql");
    keycloak.WithDataVolume();
    kafka.WithDataVolume();
}

builder.Build().Run();
