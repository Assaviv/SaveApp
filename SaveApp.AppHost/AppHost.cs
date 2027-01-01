using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var configMap = builder.Configuration.GetSection("App");
var isSecure = configMap.GetValue<bool>("AuthenticationEnabled").ToString().ToLower();
var isPersistent = configMap.GetValue<bool>("IsPersistent");


// DATABSASES: postgres, shared by every backend service.
// Each service logs in as its own role and owns only its own schema; Postgres/init creates the roles
// and schemas (fresh volume only). Services get each other's data through their APIs.
var postgres = builder.AddPostgres("postgres")
    .WithImageRegistry(null)
    .WithImage("postgres-vector")
    .WithImageTag("latest")
    .WithInitFiles("./Postgres/init")
    .WithPgAdmin();

var collectionsDb = postgres.AddDatabase("collections");
// Each service's own least-privilege login (PostgresServiceLoginExtensions.cs), so no WithReference(collectionsDb).
var collectionsServiceConnection = collectionsDb.AddServiceLogin(postgres, "collections-service");
// Can read CollectionsService's collections_read views only (Postgres/init/20-analytics.sh).
var analyticsServiceConnection = collectionsDb.AddServiceLogin(postgres, "analytics-service");
// Its own schema, plus those views (Postgres/init/30-search.sh).
var searchServiceConnection = collectionsDb.AddServiceLogin(postgres, "search-service");
// Its own schema, plus those views (Postgres/init/40-media.sh).
var mediaServiceConnection = collectionsDb.AddServiceLogin(postgres, "media-service");


// MODELS: nomic-embed-text + answer model
// The server is a CPU-only laptop: keep both models loaded (reloading one costs ~30 s and
// thrashes the disk), and run one request at a time so only one KV cache is allocated.
// Keep-alive and context size are set only here, never per request: a request with another context size reloads the model.
var ollama = builder.AddOllama("ollama")
    .WithDataVolume()
    .WithLifetime(ContainerLifetime.Persistent)
    .WithEnvironment("OLLAMA_KEEP_ALIVE", "-1")
    .WithEnvironment("OLLAMA_CONTEXT_LENGTH", "4096")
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


// MEDIA STORE: SeaweedFS, used through its S3 API only. The two keys are its only identity: with one set, unsigned requests
// are refused (without any, it lets everyone in). -ip=localhost: its parts find each other after the container gets a new address.
var mediaStoreAccessKey = builder.AddParameter("media-store-access-key",
    new GenerateParameterDefault { MinLength = 20, Special = false }, secret: true, persist: true);
var mediaStoreSecretKey = builder.AddParameter("media-store-secret-key",
    new GenerateParameterDefault { MinLength = 40, Special = false }, secret: true, persist: true);

// The image and arguments are also in MediaService's MediaFixture: change them together.
var mediaStore = builder.AddContainer("seaweedfs", "chrislusf/seaweedfs", "4.59")
    .WithArgs("server", "-s3", "-ip=localhost", "-ip.bind=0.0.0.0", "-master.telemetry=false")
    .WithEnvironment("AWS_ACCESS_KEY_ID", mediaStoreAccessKey)
    .WithEnvironment("AWS_SECRET_ACCESS_KEY", mediaStoreSecretKey)
    .WithHttpEndpoint(targetPort: 8333, name: "s3")
    .WithContainerRuntimeArgs("--memory", "512m")
    .WithHttpHealthCheck("/healthz", endpointName: "s3");
// The links are signed for this address, so media-service and the gateway must get the same one.
var mediaStoreUrl = mediaStore.GetEndpoint("s3");


// BACKEND: collections-service, on its launchSettings port 5056
var server = builder.AddDotnetProject("collections-service", "../CollectionsDB/src/CollectionsService.csproj")
    .WithEnvironment("CollectionsDB__ConnectionString", collectionsServiceConnection)
    .WithReference(kafka)                    // ConnectionStrings__kafka
    .WaitFor(collectionsDb)
    .WaitFor(kafka)
    .WithHttpHealthCheck("/health")
    .WithExternalHttpEndpoints(); 


// BACKEND: analytics-service (GET api/Analytics/overview), on its launchSettings port 5057
var analytics = builder.AddDotnetProject("analytics-service", "../AnalyticsService/src/AnalyticsService.csproj")
    .WithEnvironment("AnalyticsDB__ConnectionString", analyticsServiceConnection)
    // CollectionsService creates the read views at its startup.
    .WaitFor(server)
    .WithHttpHealthCheck("/health");


// BACKEND: search-service (api/RAG, card vectors fed from Kafka), on its launchSettings port 5058
var search = builder.AddDotnetProject("search-service", "../SearchService/src/SearchService.csproj")
    // Unproxied: Aspire's proxy doesn't pass a client abort on, and a closed chat must stop Ollama.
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
    // CollectionsService creates the events topic and the read view.
    .WaitFor(server)
    .WithHttpHealthCheck("/health");


// BACKEND: suggest-service (POST api/Suggest), on its launchSettings port 5059. It needs only Ollama.
var suggest = builder.AddDotnetProject("suggest-service", "../SuggestService/src/SuggestService.csproj")
    // Unproxied, like search-service: a dropped suggestion must stop Ollama.
    .WithEndpoint("http", e => e.IsProxied = false)
    // Suggest here and Answer (search-service) are configured separately, so either could move to its own Ollama. They share
    // one, so they get the same model: the server then keeps a single answer model loaded.
    .WithEnvironment("Suggest__Ollama__Endpoint", ollama.GetEndpoint("http"))
    .WithEnvironment("Suggest__Ollama__Model", answerModelName)
    .WaitFor(answerModel)
    .WithHttpHealthCheck("/health");


// BACKEND: media-service (api/Media: signed links to the store), on its launchSettings port 5062
var media = builder.AddDotnetProject("media-service", "../MediaService/src/MediaService.csproj")
    .WithEnvironment("MediaDB__ConnectionString", mediaServiceConnection)
    .WithEnvironment("Media__Store__Endpoint", mediaStoreUrl)
    .WithEnvironment("Media__Store__AccessKey", mediaStoreAccessKey)
    .WithEnvironment("Media__Store__SecretKey", mediaStoreSecretKey)
    .WaitFor(collectionsDb)
    .WaitFor(mediaStore)
    // CollectionsService creates the read view the cleanup will use.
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
    .WithEnvironment("SUGGEST_SERVICE_URL", suggest.GetEndpoint("http"))
    .WithEnvironment("MEDIA_SERVICE_URL", media.GetEndpoint("http"))
    .WithEnvironment("MEDIA_STORE_URL", mediaStoreUrl)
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
    mediaStore.WithVolume("collections-media", "/data");
}

builder.Build().Run();
