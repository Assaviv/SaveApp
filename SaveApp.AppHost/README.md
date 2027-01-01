# SaveApp.AppHost

The .NET Aspire orchestrator for local development. One command starts the whole system and wires the services together with connection strings and environment variables.

```bash
aspire run        # from the repo root (aspire.config.json points here)
```

## Architecture

```mermaid
flowchart LR
    subgraph Containers
        PG[("postgres<br/>image: postgres-vector")]
        PGA[pgAdmin]
        OL["ollama<br/>nomic-embed-text, qwen3:4b-instruct-2507"]
        KC["keycloak :8443<br/>realm import ./Realms"]
        SW[("seaweedfs<br/>S3 API, images + audio")]
        KF["kafka + kafka-ui<br/>topic collections.events.v1"]
    end

    subgraph Processes
        CS["collections-service<br/>(CollectionsDB project)"]
        AS["analytics-service :5057<br/>(AnalyticsService project)"]
        SS["search-service :5058<br/>(SearchService project)"]
        SG["suggest-service :5059<br/>(SuggestService project)"]
        MS["media-service :5062<br/>(MediaService project)"]
        GW["gateway :8000<br/>./gradlew bootRun"]
        UI["SaveAppUI / save-app-web :4200<br/>nx serve -c aspire"]
    end

    PGA --- PG
    INIT["Postgres/init<br/>roles, schemas, grants"] -.->|fresh volume| PG
    CS -->|"CollectionsDB__ConnectionString<br/>(role collections_service)"| PG
    CS -->|"ConnectionStrings__kafka<br/>(CAP event outbox)"| KF
    AS -->|"AnalyticsDB__ConnectionString<br/>(role analytics_service, read views only)"| PG
    KF -->|"ConnectionStrings__kafka<br/>(event consumer)"| SS
    SS -->|"SearchDB__ConnectionString<br/>(role search_service, own schema + read views)"| PG
    SS -->|"Embedding__* / Answer__Ollama__*"| OL
    SG -->|"Suggest__Ollama__*"| OL
    MS -->|"MediaDB__ConnectionString<br/>(role media_service, own schema)"| PG
    MS -->|"Media__Store__*"| SW
    GW -->|"COLLECTIONS_DB_URL"| CS
    GW -->|"ANALYTICS_SERVICE_URL"| AS
    GW -->|"SEARCH_SERVICE_URL"| SS
    GW -->|"SUGGEST_SERVICE_URL"| SG
    GW -->|"MEDIA_SERVICE_URL"| MS
    GW -->|"MEDIA_STORE_URL"| SW
    GW -->|"KEYCLOAK_ISSUER_URI / JWK_SET_URI"| KC
    UI -->|"/api proxy"| GW
    UI -.->|login| KC
```

Startup order: `collections-service` waits for the database and Kafka, `analytics-service` waits for `collections-service` (it creates the read views), `search-service` waits for the database, Kafka, both models and `collections-service` (it creates the events topic and the read views), `suggest-service` waits only for the answer model, `media-service` waits for the database, `seaweedfs` and `collections-service`, and `gateway` waits for Keycloak.

### Postgres (shared by all services)

One Postgres instance for every backend service. Each service logs in as its own role and owns only its own schema; another service reads its data through its API or its user-scoped read views, never its tables. `WithInitFiles("./Postgres/init")` copies `Postgres/init/*.sh` (one file per service, run in name order) into `/docker-entrypoint-initdb.d`, which runs **only when the data volume is empty**:

| Object | What |
|---|---|
| database `collections` | The one `AddDatabase("collections")` names (Aspire skips its own `CREATE` when it exists). `vector` extension in `public`, for SearchService (only a superuser can create it). |
| role `collections_service` (LOGIN) | Owns the schema `collections` (tables, EF history, triggers). Password: the `collections-service-password` parameter (generated, saved in user secrets). The service gets a connection string with this role, not the superuser. |
| schema `collections_read`, role `shared_reader` (NOLOGIN) | CollectionsService's read views (owned by `collections_service`). Default privileges give `shared_reader` `SELECT` on every view created there; it has no access to `collections`. |
| role `analytics_service` (LOGIN, in `shared_reader`), schema `analytics` | `20-analytics.sh`. AnalyticsService reads through the views only; `analytics` is its own (empty) schema. Password: the `analytics-service-password` parameter. |
| role `search_service` (LOGIN, in `shared_reader`), schema `search` | `30-search.sh`. SearchService's card vectors. It reads the found cards through the views only. Password: the `search-service-password` parameter. |
| role `media_service` (LOGIN, in `shared_reader`), schema `media` | `40-media.sh`. MediaService's record of each uploaded file. Password: the `media-service-password` parameter. |

A new service with data adds its own init file with its schema and role, and gets its login in `AppHost.cs` from `AddServiceLogin` (`PostgresServiceLoginExtensions.cs`): the password parameter, Postgres's env var and the connection string all follow from the service's name. With `IsPersistent: true` the volume keeps the old state, so after changing the script (or on a volume from before it) run `docker volume rm collections-pgdata` once.

### Ollama

The server is a CPU-only laptop, so `ollama` runs with `OLLAMA_KEEP_ALIVE=-1` (never unload a model; a reload took ~30 s and thrashed the disk), `OLLAMA_CONTEXT_LENGTH=4096` (the context size of the answer model; `nomic-embed-text` sets its own), `OLLAMA_MAX_LOADED_MODELS=2` (embedding and answer model stay loaded together) and `OLLAMA_NUM_PARALLEL=1` (one KV cache). The services never send a context size or keep-alive, so an Ollama started outside Aspire needs the first two variables as well, or it uses its own defaults. The answer model is `qwen3:4b-instruct-2507-q4_K_M` (~2.5 GB), picked to keep RAM free. `search-service` uses both models (answers) and `suggest-service` only the answer model (suggestions); each waits for its models to be pulled. The container is persistent: if it keeps old env values after a change, `docker rm` it once (the model volume stays).

### Kafka

`kafka` (with `kafka-ui`) carries CollectionsService's change events (topic `collections.events.v1`, see [CollectionsDB → Events](../CollectionsDB/README.md#events)). `KAFKA_HEAP_OPTS=-Xmx512m -Xms256m` caps its heap, since the laptop also keeps two Ollama models loaded. With `IsPersistent` it gets a data volume, so unsent and sent events survive a restart. `collections-service` (producer) and `search-service` (consumer) get `ConnectionStrings__kafka` from `WithReference(kafka)`. Reset the Postgres and Kafka volumes together: a new Kafka has no events for the cards of an old database.

### SeaweedFS

`seaweedfs` (`chrislusf/seaweedfs`, a pinned tag, at most 512 MB of memory) holds the uploaded images and songs. Only its S3 port is published.

- **No anonymous access.** `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` (the generated, persisted parameters `media-store-access-key` and `media-store-secret-key`) are its only identity. Without one it would accept unsigned requests, and the gateway's `/api/files/media/**` needs no login.
- `media-service` (`Media__Store__Endpoint`) and the gateway (`MEDIA_STORE_URL`) get the same address, because the links are signed for it.
- `-ip=localhost` lets its parts find each other when a recreated container gets a new address. `-master.telemetry=false` turns off its usage reports.
- With `IsPersistent` it gets the volume `collections-media`. Reset it together with the Postgres volume.

### Telemetry

The Aspire dashboard receives traces, metrics and logs from the backend services. A request shows as one trace: gateway → service → Postgres/Ollama.

| Resource | How |
|---|---|
| `collections-service`, `analytics-service`, `search-service`, `suggest-service`, `media-service` | [SaveApp.ServiceDefaults](../SaveApp.ServiceDefaults/README.md). collections-service adds the `CollectionsService.Events` meter (outbox metrics) and CAP's publish spans; search-service adds the `SearchService.Events` meter. |
| `gateway` | OpenTelemetry Java agent, from `WithOtlpExporter()`. Java doesn't trust the dashboard's ASP.NET dev certificate, so `WithCertificateTrustConfiguration` passes Aspire's CA bundle as `OTEL_EXPORTER_OTLP_CERTIFICATE`. |
| `keycloak` | Keycloak's built-in OpenTelemetry. `WithKeycloakTelemetry()` (`KeycloakTelemetryExtensions.cs`) maps the `OTEL_*` values onto `KC_TRACING_*` / `KC_TELEMETRY_*` (including the API-key header), enables the `opentelemetry-logs` and `opentelemetry-metrics` features, and sets `KC_TRUSTSTORE_PATHS` to Aspire's CA bundle. |

Use `aspire otel logs|spans|traces <resource>` to read telemetry from the terminal.

## Configuration

`appsettings.json` → `App` section:

| Key | Effect |
|---|---|
| `AuthenticationEnabled` | Passed to the gateway as `APP_SECURITY_ENABLED`. |
| `Realm`, `ClientId` | Keycloak realm (`save-app`) and the web client. |
| `KeycloakUrl` / `KeycloakPublicUrl` | Both are accepted token issuers. The public URL is the Tailscale host, which the mobile app uses. |
| `IsPersistent` | When `true`, Postgres, Keycloak, Kafka and SeaweedFS get data volumes. When `false`, all data is lost on restart (and the init script runs on every start). |

`Realms/save-app-realm.json` is imported into Keycloak at startup. It defines the `save-app` realm, the public PKCE clients `save-app-ui` and `save-app-mobile`, and their redirect URIs (web origins, `capacitor://localhost`, `com.aviv.saveapp:/…`).

## Prerequisites

- Build the Postgres image: `docker build -f CollectionsDB/Dockerfile.postgres -t postgres-vector CollectionsDB`
- `npm install` in `SaveApp-UI/`. The AppHost runs it with `install: false`, so it won't install for you.
- JDK 25 for the gateway.
