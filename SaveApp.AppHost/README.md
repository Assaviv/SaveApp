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
        KF["kafka + kafka-ui<br/>topic collections.events.v1"]
    end

    subgraph Processes
        CS["collections-service<br/>(CollectionsDB project)"]
        AS["analytics-service :5057<br/>(AnalyticsService project)"]
        SS["search-service :5058<br/>(SearchService project)"]
        GW["gateway :8000<br/>./gradlew bootRun"]
        UI["SaveAppUI / save-app-web :4200<br/>nx serve -c aspire"]
    end

    PGA --- PG
    INIT["Postgres/init<br/>roles, schemas, grants"] -.->|fresh volume| PG
    CS -->|"CollectionsDB__ConnectionString<br/>(role collections_service)"| PG
    CS -->|"Embedding__* / Answer__Ollama__* / Suggest__Ollama__*"| OL
    CS -->|"ConnectionStrings__kafka<br/>(CAP event outbox)"| KF
    AS -->|"AnalyticsDB__ConnectionString<br/>(role analytics_service, read views only)"| PG
    KF -->|"ConnectionStrings__kafka<br/>(CAP consumer)"| SS
    SS -->|"SearchDB__ConnectionString<br/>(role search_service, own schema)"| PG
    SS -->|"Embedding__*"| OL
    GW -->|"COLLECTIONS_DB_URL"| CS
    GW -->|"ANALYTICS_SERVICE_URL"| AS
    GW -->|"KEYCLOAK_ISSUER_URI / JWK_SET_URI"| KC
    UI -->|"/api proxy"| GW
    UI -.->|login| KC
```

Startup order: `collections-service` waits for the database and Kafka, `analytics-service` waits for `collections-service` (it creates the read views), `search-service` waits for the database, Kafka, the embedding model and `collections-service` (it creates the events topic and the `cards` table its foreign key needs), and `gateway` waits for Keycloak.

### Postgres (shared by all services)

One Postgres instance for every backend service. Each service logs in as its own role and owns only its own schema; another service reads its data through its API or its user-scoped read views, never its tables. `WithInitFiles("./Postgres/init")` copies `Postgres/init/*.sh` (one file per service, run in name order) into `/docker-entrypoint-initdb.d`, which runs **only when the data volume is empty**:

| Object | What |
|---|---|
| database `collections` | The one `AddDatabase("collections")` names (Aspire skips its own `CREATE` when it exists). `vector` extension in `public`. |
| role `collections_service` (LOGIN) | Owns the schema `collections` (tables, EF history, triggers). Password: the `collections-service-password` parameter (generated, saved in user secrets). The service gets a connection string with this role, not the superuser. |
| schema `collections_read`, role `shared_reader` (NOLOGIN) | CollectionsService's read views (owned by `collections_service`). Default privileges give `shared_reader` `SELECT` on every view created there; it has no access to `collections`. |
| role `analytics_service` (LOGIN, in `shared_reader`), schema `analytics` | `20-analytics.sh`. AnalyticsService reads through the views only; `analytics` is its own (empty) schema. Password: the `analytics-service-password` parameter. |
| role `search_service` (LOGIN, not in `shared_reader`), schema `search` | `30-search.sh`. SearchService's card vectors and CAP tables. It can read no other schema. It may only reference `collections` tables, for the foreign key that deletes a vector with its card. Password: the `search-service-password` parameter. |

A new service adds its own init file with its schema and role, and gets its connection string from `collectionsDb.AddServiceLogin(postgres, "<name>-service")` (`PostgresServiceLoginExtensions.cs`), which creates the `<name>-service-password` parameter and passes it to Postgres as `<NAME>_SERVICE_PASSWORD`. With `IsPersistent: true` the volume keeps the old state, so after changing the script (or on a volume from before it) run `docker volume rm collections-pgdata` once.

### Ollama

The server is a CPU-only laptop, so `ollama` runs with `OLLAMA_KEEP_ALIVE=-1` (never unload a model; a reload took ~30 s and thrashed the disk), `OLLAMA_MAX_LOADED_MODELS=2` (embedding and answer model stay loaded together) and `OLLAMA_NUM_PARALLEL=1` (one KV cache). The answer model is `qwen3:4b-instruct-2507-q4_K_M` (~2.5 GB), picked to keep RAM free. `collections-service` waits for both models to be pulled before it starts. The container is persistent: if it keeps old env values after a change, `docker rm` it once (the model volume stays).

### Kafka

`kafka` (with `kafka-ui`) carries CollectionsService's change events (topic `collections.events.v1`, see [CollectionsDB → Events](../CollectionsDB/README.md#events)). `KAFKA_HEAP_OPTS=-Xmx512m -Xms256m` caps its heap, since the laptop also keeps two Ollama models loaded. With `IsPersistent` it gets a data volume, so unsent and sent events survive a restart. `collections-service` (producer) and `search-service` (consumer) get `ConnectionStrings__kafka` from `WithReference(kafka)`. Reset the Postgres and Kafka volumes together: SearchService would replay old events into a new database.

### Telemetry

The Aspire dashboard receives traces, metrics and logs from the backend services. A request shows as one trace: gateway → collections-service → Postgres/Ollama.

| Resource | How |
|---|---|
| `collections-service`, `analytics-service`, `search-service` | [SaveApp.ServiceDefaults](../SaveApp.ServiceDefaults/README.md). collections-service adds the `CollectionsService.Events` meter (outbox metrics) and CAP's publish spans; search-service adds the `SearchService.Events` meter and CAP's consume spans. |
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
| `IsPersistent` | When `true`, Postgres and Keycloak get data volumes. When `false`, all data is lost on restart (and the init script runs on every start). |

`Realms/save-app-realm.json` is imported into Keycloak at startup. It defines the `save-app` realm, the public PKCE clients `save-app-ui` and `save-app-mobile`, and their redirect URIs (web origins, `capacitor://localhost`, `com.aviv.saveapp:/…`).

## Prerequisites

- Build the Postgres image: `docker build -f CollectionsDB/Dockerfile.postgres -t postgres-vector CollectionsDB`
- `npm install` in `SaveApp-UI/`. The AppHost runs it with `install: false`, so it won't install for you.
- JDK 25 for the gateway.
