# CLAUDE.md

Save App ("Collections") is a personal memory app. Users keep **Collections**, which are ordered lists of typed **Cards**, and can ask a chat bot about them using RAG (pgvector search plus a local LLM). It runs as a web app and as an Android app (Capacitor). Android's share sheet sends items into an "inbox" collection.

## Repository layout

| Path | What it is | Stack |
|---|---|---|
| `SaveApp.AppHost/` | Local orchestrator. Starts every service below. | .NET Aspire 17.0 (net10.0) |
| `SaveApp.ServiceDefaults/` | Shared `AddServiceDefaults()`: OpenTelemetry (ASP.NET Core, HttpClient, Npgsql, runtime) + health checks, exported to the Aspire dashboard over OTLP. | OpenTelemetry .NET |
| `CollectionsDB/` | Backend REST API + RAG. Project/assembly name is `CollectionsService`. | ASP.NET Core 10, EF Core + Npgsql + pgvector, OllamaSharp |
| `SaveAppGateway/` | API gateway: validates the JWT, then proxies `/api/**` to the backend. | Spring Boot 4.1 / Spring Cloud Gateway (WebFlux), Java 25, Gradle |
| `SaveApp-UI/` | Frontend monorepo: `save-app-web` and `save-app-mobile` apps plus shared libs. | Nx 19, Angular 18, Capacitor 8, Jest |
| `contracts/` | OpenAPI 3.1 source of truth for every wire shape (`schemas/*.yaml` + `collections-api.yaml`). Each stack generates its models from it. See [contracts/README.md](contracts/README.md). | OpenAPI, Redocly lint |
| `scripts/gen-schemas.sh` | Lints `contracts/`, regenerates the TS types and builds C# and Java. Drift check: `scripts/gen-schemas.sh && git diff --exit-code` (no CI, run before pushing). | bash |
| `CollectionsArchitecture/` | draw.io architecture diagram | |
| `.agents/skills/` | Aspire agent skills (aspire, aspireify, aspire-deployment, …) | |

`Collections.slnx` contains the three .NET projects. The real JS workspace is `SaveApp-UI/` (it also holds `@aparajita/capacitor-secure-storage`, used by the mobile `AuthService`).

## Request flow

```
Angular (web :4200 / Capacitor Android)
   │  Bearer <Keycloak JWT>
   ▼
SaveAppGateway (:8000)  ── validates JWT against Keycloak JWKS (allowed issuers list)
   │  strips client X-Profile, sets X-Profile: {"id": <sub>, "name": <name|preferred_username>}
   ▼
CollectionsService (/api/Collections, /api/RAG)
   │  CurrentUser reads X-Profile → UserId
   ▼
Postgres + pgvector (custom image)      Ollama (nomic-embed-text, qwen3:4b-instruct-2507)
```

- **Multi-tenancy lives in `CollectionsDBContext`.** Global query filters scope `collections`, `cards`, `card_embeddings` and `tombstones` to `ICurrentUser.UserId`, and `SaveChanges` stamps `UserId` on new rows. Repositories never filter by user themselves. Don't add per-query user filters, and don't bypass the filters (`IgnoreQueryFilters`) without a good reason.
- Code with no HTTP request (e.g. consumers) resolves `IUserContext` in its own scope and calls `Set(userId)`. Don't bypass the filters.
- **One Postgres for every backend service.** Each service has its own schema and login role and writes only there (CollectionsService: schema `collections`, role `collections_service`, EF history `collections."__EFMigrationsHistory"`). The EF filters protect only EF queries, so **the only cross-service read path is the `collections_read` views** (`collections_v1`, `cards_v1`; `Persistence/Sql/views.sql`, contract `contracts/db/collections_read.yaml`). They filter by `current_setting('app.user_id', true)` (`security_barrier`): a reader runs `SET LOCAL app.user_id = '<sub>'` in its transaction or gets no rows. Readers log in as members of the `shared_reader` role (`SELECT` on those views only) and `WaitFor(collections-service)` in the AppHost so the views exist. Views change by adding columns at the end; a breaking change is a new `*_v2`. Raw SQL must schema-qualify every name (`collections.user_versions`, …).
- `CurrentUser.UserId` **throws `UnauthorizedAccessException` when no `X-Profile` header is present.** Calling the backend directly (Swagger, curl) without that header fails on any DB access. Pass a header such as `X-Profile: {"id":"dev","name":"dev"}`.
- With gateway security off (`APP_SECURITY_ENABLED=false`), the gateway *removes* `X-Profile`, so DB calls through it fail as well.

## Running locally

The normal path is Aspire from the repo root (`aspire.config.json` points at the AppHost):

```bash
aspire run          # or: dotnet run --project SaveApp.AppHost
```

The AppHost starts:
- `postgres` from the **local image `postgres-vector:latest`**. Build it once with `docker build -f CollectionsDB/Dockerfile.postgres -t postgres-vector CollectionsDB`. pgAdmin is included. `WithInitFiles("./Postgres/init")` runs `SaveApp.AppHost/Postgres/init/10-collections.sh` **on a fresh data volume only**: it creates the `collections` DB, the `vector` extension, the `collections_service` login (password: the generated, persisted `collections-service-password` parameter) and `shared_reader` group roles, and the `collections` / `collections_read` schemas with their grants. With `IsPersistent: true`, a change to that script (or a volume from before it) needs `docker volume rm collections-pgdata`.
- `ollama` (persistent container + volume) with the models `nomic-embed-text` and `qwen3:4b-instruct-2507-q4_K_M`. The host is a CPU-only laptop, so it sets `OLLAMA_KEEP_ALIVE=-1`, `OLLAMA_MAX_LOADED_MODELS=2` and `OLLAMA_NUM_PARALLEL=1` to keep both models loaded (a reload costs ~30 s). `LlmWarmupService` loads the answer model at backend startup. `OllamaCardAnswerService` logs Ollama's timings and adds them to an `llm.answer` span. It sends the configured `Answer:Ollama:ContextTokens` (default 4096) on every request, warm-up included (a different value reloads the model), and cuts each card value at `Answer:MaxCardChars` (default 3000).
- `collections-service`, unproxied on its launchSettings port 5056 (Aspire's proxy doesn't pass a client abort on, so a dropped suggestion kept Ollama busy), which receives the connection string (as `collections_service`, never the superuser; no `WithReference(collectionsDb)`) and `Embedding__*`, `Answer__Ollama__*` and `Suggest__Ollama__*` env vars. The AppHost gives both LLM sections the same Ollama endpoint and model; `ContextTokens` and `KeepAlive` keep their equal defaults, so they share one loaded model.
- `keycloak` on 8443, importing `SaveApp.AppHost/Realms/save-app-realm.json` (realm `save-app`, clients `save-app-ui` and `save-app-mobile`). `WithKeycloakTelemetry()` (`KeycloakTelemetryExtensions.cs`) maps the `OTEL_*` vars onto Keycloak's own `KC_TRACING_*` / `KC_TELEMETRY_*` options and trusts Aspire's CA bundle.
- `gateway` through `./gradlew bootRun` in `SaveAppGateway/` on port 8000 with Spring profile `dev`. `WithOtlpExporter()` sets `OTEL_*`, which makes `bootRun` attach the OpenTelemetry Java agent. `OTEL_EXPORTER_OTLP_CERTIFICATE` (Aspire's CA bundle) lets Java trust the dashboard's dev certificate. That profile trusts `SaveAppGateway/certs/keycloak-dev.pem`.
- The `save-app-web` Nx app on https 4200, run with `-c aspire`. **`npm install` is not run** (`install: false`), so run `npm install` in `SaveApp-UI/` yourself first.

AppHost config (`SaveApp.AppHost/appsettings.json` → `App`): `AuthenticationEnabled`, `Realm`, `KeycloakUrl`, `KeycloakPublicUrl` (Tailscale host), `IsPersistent`. When `IsPersistent` is true, Postgres and Keycloak get data volumes. Otherwise the data is thrown away on every run.

## Commands

### Backend (`CollectionsDB/`)
```bash
dotnet build
dotnet run                                   # Swagger UI at /swagger in Development (serves contracts/collections-api.yaml)
dotnet tool restore                          # dotnet-ef 10.0.14 (local tool manifest)
dotnet ef migrations remove && dotnet ef migrations add InitialCreate -o Persistence/Migrations   # schema change: regenerate the one migration
```
Migrations are applied automatically at startup (`db.Database.Migrate()` in `Program.cs`). **There is no production, so the repo keeps one squashed `InitialCreate` and never adds migrations:** on a schema change, regenerate it and reset dev databases. Raw SQL EF can't express (the sync triggers) lives in `Persistence/Sql/*.sql`, never in a migration: every file is embedded and run after `Migrate()` on each startup, so it must stay idempotent (`CREATE OR REPLACE`, `IF NOT EXISTS`). There is no .NET test project.

### Gateway (`SaveAppGateway/`)
```bash
./gradlew bootRun
./gradlew test
```

### Frontend (`SaveApp-UI/`)
```bash
npm install
npx nx serve save-app-web                    # dev config → environment.local.ts (auth disabled), https, proxies /api → localhost:8000
npx nx serve save-app-web -c aspire          # environment.aspire.ts (Keycloak at keycloak-collections.dev.localhost:8443)
npx nx serve save-app-mobile
npx nx test <project>                        # e.g. data-access, feature-cards, ui
npx nx test <project> --testFile=<file.spec.ts>
npx nx lint <project>
npx nx build save-app-mobile && npx cap sync android   # run cap from apps/save-app-mobile
```
Nx projects: `save-app-web`, `save-app-mobile`, `data-access`, `feature-cards`, `feature-chat`, `feature-collections`, `feature-inputs`, `feature-security`, `feature-settings`, `ui`. `libs/shared/models` (`@save-app/models`) is only a tsconfig path alias with no `project.json`. `libs/shared/assets` holds the WebP images (`bookmark.webp`, `icons/*.webp`) shared by both apps: each app's build copies it to the site root next to its own `public/`. Add images there as `.webp`, not to an app's `public/`.

Formatting: Prettier with `singleQuote: true`.

## Backend structure (`CollectionsDB/`)

Layered, namespace `CollectionsDB.*`:
- `Api/Controllers`: `CollectionsController` (`api/Collections`) and `RAGController` (`api/RAG`).
- **Wire DTOs are generated, never hand-written.** `NSwag.MSBuild` generates them from `contracts/collections-api.yaml` into `obj/Contracts.g.cs` (namespace `CollectionsDB.Api.Contracts`) on build. `Api/Mapping/CollectionMapper` / `SyncMapper` map them to domain objects at the controller; enums cross **by name**, and travel as strings (`JsonStringEnumConverter`). `CurrentUser` parses `X-Profile` into the generated `UserProfile` (the gateway generates the same model). To change a wire shape, edit `contracts/` and run `scripts/gen-schemas.sh`. `Api/Contracts/Search/CardSearchResult` is the only hand-written type left there (kept for future use).
- `Application/`: `CollectionsService` (creates embeddings on card create/update; embedding failures are logged and the card is still saved without one), `RagService`, `ICurrentUser`.
- `Domain/`: `Collection`, `Card` (`Value` is a `JsonElement?` stored as `jsonb`; `CardType` is stored as a string), `CardEmbedding` (separate table, `vector(768)`, cascade delete, its own indexed `UserId` shadow column), `Sync/Tombstone` (one row per deleted card/collection).
- **Sync versions.** `collections.version` / `cards.version` hold a per-user counter (`user_versions`, raw SQL, not an EF entity). A `BEFORE INSERT OR UPDATE` trigger stamps the next value on every write. `AFTER DELETE` triggers (`write_card_tombstone`, `write_collection_tombstone`) write a `tombstones` row with its own version and `deleted_at` (default `now()`), cascaded card deletes included; a CHECK limits `kind` to `card`/`collection`. `TombstonePurgeService` (daily, `Sync:TombstoneRetentionDays` default 90, `Sync:TombstonePurgeInterval` default 1 day) deletes older tombstones for all users in one raw SQL statement (a system job, so it bypasses the query filters on purpose) and raises `user_versions.purged_before` to the highest version deleted. The counter row lock makes commit order equal version order. `version` is read-only for EF (`ValueGeneratedOnAddOrUpdate`, save behavior `Ignore`).
- `Persistence/`: `CollectionsDBContext`, `EfCollectionsRepository`, migrations.
- `Services/Embeddings/EmbeddingService`: OpenAI-compatible `/v1/embeddings`. Uses the nomic prefixes `search_document:` and `search_query:`.
- `Services/Llm/OllamaCardAnswerService`: streams the answer. Its system prompt treats memory text as untrusted data.
- **LLM services stand alone.** `OllamaCardAnswerService` (`Answer` section, `AnswerOptions`) and `OllamaCardSuggestService` (`Suggest` section, `SuggestOptions`) never reference each other. Each has its own `Ollama` subsection, the shared `OllamaChatOptions` type (`Endpoint`, `Model`, `ContextTokens`, `KeepAlive`, `Timeout`), which builds the client and every `ChatRequest`. Each section is validated at startup by a source-generated `[OptionsValidator]` (`[ValidateObjectMembers]` covers the nested `Ollama`). Shared helpers live in their own files (`TextLimits.Truncate`, `OllamaTimings`). Two services on the **same** Ollama server must keep `Model`, `ContextTokens` and `KeepAlive` equal, or Ollama reloads the model between them.

API notes:
- Collection IDs are 36-character GUID strings created **by the client**. Routes use `{id:length(36)}`.
- Card endpoints are `POST` / `PUT` / `DELETE` on `api/Collections/{id}/Cards`. DELETE takes the body `{ cardId }`. POST stores the client's `rank`. PUT updates content only and never changes `Rank`.
- Collection and card responses carry `version`. There is **no `GET api/Collections` list**: clients get collection metadata from `GET api/Sync/changes`. `GET api/Collections/{id}` returns all of a collection's cards in `(Rank, Id)` order. It is how a client loads a collection the first time it is opened (no paging).
- `POST api/Collections` (`{ id, title, description, emoji }`) and `PUT api/Collections/{id}` (`{ title, description, emoji }`, 404 if missing) are **metadata only**: they never create or delete cards.
- **Creates must stay idempotent.** `POST api/Collections` and `POST …/Cards` with an ID that already exists are no-ops (201). The client outbox replays a change whose response it never got (app frozen in the background, 30 s sync timeout). A duplicate-key 500 would fail on every retry and block every change queued after it.
- **Card order is a fractional-index `Rank`** (string, `COLLATE "C"`, sorted by `(Rank, Id)`). **Only the client creates ranks** (`libs/data-access/src/lib/rank.ts`, wrapping the npm package `fractional-indexing`; don't hand-write key generation). The server stores them as sent. A reorder changes only the dragged card.
- **Inbox:** each user has one `Collection.Kind = INBOX`, with ID `InboxId.For(userId)` (UUIDv5). `EnsureInboxAsync` creates it lazily, only on a sync reset (`since=0`). It is pinned first, the server ignores any `Kind` sent by the client, and DELETE on it is a no-op returning 204.
- `POST api/Collections/{targetId}/Cards/{cardId}/move` with `{ rank }` (required) moves a card to that rank in the target, keeping its ID and embedding. Same collection + rank = **reorder**. Idempotent. On the client: `CollectionsFacade.moveCard` / `reorderCards` → outbox `moveCard` change. For a move to another collection, the Dexie store picks a rank at the end of the target. On web, dragging a card onto a sidebar collection tile does such a move: tiles carry `data-card-drop-target`, and `CardsViewComponent` picks the tile under the pointer at release (not CDK connected drop lists, which keep the last list hovered), with the effect in `cards-view/vacuum-drop.ts`.
- `POST api/Suggest` (`SuggestController` → `OllamaCardSuggestService`) completes the **value** of a card being typed (never the key): `{ cardType, key, value, collection? }` → `{ text }` to append. KEY_VALUE/STORY only; the value must be one paragraph (no newline, ≤ `Suggest:MaxValueChars`, default 1000; the client's `MAX_SUGGEST_INPUT` must not exceed it). The client also sends the selected collection's title, description and last 3 cards as `examples`, so the completion matches the collection; the server cuts all of that context to the other `Suggest:*` limits (`SuggestOptions`, validated at startup). Ollama errors return 503. Reads no DB data (the client sends the collection context). Configured by `Suggest:Ollama` (30 s timeout); it keeps the typed text last in the prompt so Ollama reuses the cached prefix.
- `POST api/RAG/search` takes a **bare JSON string** as the body (bound to a `string?`; empty → 400). It responds with SSE events: `cards` (JSON array), then several `token` events, then `done`, or `error` on failure. Search ranks only the user's own embeddings (exact scan through the `UserId` index, no vector index), keeps those with cosine distance ≤ 0.5, and returns the nearest 3 at most.
- `GET api/Sync/changes?since=V&limit=500` (`SyncController` → `SyncService` → `EfSyncRepository`) returns `{ version, hasMore, reset, collections, cards, deleted }` (`deleted[].kind` is `CARD` / `COLLECTION`; the table stores lower case): collections (`CollectionMetadataResponse`: no `cards` field), cards (flat, each with its `collectionId`) and tombstones with `version > V`, merged in version order, at most `limit` (clamped 1–1000). The client sends the returned `version` as the next `since` and repeats while `hasMore`. `since=0` is a **reset**: the current counter plus every collection, no cards or deletions. So is `0 < since < purged_before` (deletions it needs were purged); `purged_before` is read in the same snapshot. `since < 0` → 400. All reads of a request run in **one `REPEATABLE READ` transaction** (one snapshot, so the watermark never skips a row that commits mid-request); keep any new query of this endpoint inside it. On `since=0` only, `EnsureInboxAsync` runs before it (every device starts with a reset, so deltas skip it). `CollectionResponse` and `CardResponse` carry `version`; `CollectionResponse` / `CollectionMetadataResponse` also carry `ordinal` (identity insertion order, `Collection.Ordinal`) and no response exposes `UserId`. The client stores `ordinal` as the row's `position`, so every device has the same collection order.

## Frontend structure (`SaveApp-UI/`)

- **`data-access`**: `CollectionsFacade` is the API for components. It pins the inbox first (`inbox$`), refuses to delete it, and exposes `moveCard`. `provideDataAccess(config, environment.dataAccess)` always binds `CollectionsApi` to **`DexieCollectionsDB`**: Dexie 4, with separate `collections` / `cards` / `outbox` / `meta` tables. Collection rows also hold `version` and `cardsLoaded`, card rows `version` (server row versions); `meta` holds `{ key: 'watermark', value }` (default 0). **Delta sync:** a sync pass uploads the outbox, then loops `GET api/Sync/changes?since=<watermark>` while `hasMore`; `applyDelta` (`apply-changes.ts`) applies each page and writes its `version` as the watermark in one transaction. It upserts collection metadata (`position` = the server's `ordinal`; known ones keep `cardsLoaded`, new ones are unloaded), stores every newer card whatever its collection (under its current `collectionId`, so moves just work), and applies tombstones (a collection tombstone drops its local cards). Rows whose local version is the same or newer are skipped, and so are rows locked **by row id** (`lockedRows`: cards the outbox references, collections it creates or deletes); the watermark still advances. `reset: true` (the answer to `since=0`) wipes all but locked rows (the outbox stays) and writes every collection unloaded; collections that were loaded before are re-loaded after that pass. Keep delta logic in `apply-changes.ts`, not in `dexie-collections-db.ts`. **Cards load on open.** Opening a collection (`CardsViewComponent`, web and mobile) calls `facade.loadCards(id)`; it is a no-op once loaded or while a load runs, sets `cardsLoaded = true` *before* the `GET api/Collections/{id}` (so a sync during the load stores newer cards and the version check keeps them), and resets it on failure (the load is also retried after the next successful sync pass). `apply-changes.ts` (`applyCollectionCards`) stores the response, skipping cards locked by the outbox and cards whose local version is the same or newer, and never deletes local cards. The inbox loads after every sync pass (share drain, drop targets). A card created in or moved into an unloaded collection goes after the local last rank (a guess, marked `shortcut:`). The old hand-written IndexedDB store was removed with no migration, so clear the browser DB on devices that ran it. `CollectionsDB` is only the HTTP client the Dexie store syncs through, not a `CollectionsApi`. Every option (`dbName`, `pollIntervalMs`, `unsyncedDebounceMs`, `syncOnVisible`) lives in each app's environment file, and all environment files must keep the `dataAccess` block. The client models are split: `CollectionsApi.collections$()` is a `liveQuery` over the `collections` table only (`CollectionMetadata[]`, no cards; the facade's `collections$` / `collectionList$` / `inbox$`), and `cards$(id)` is a `liveQuery` over that collection's `[collectionId+rank]` range, so a write re-runs only the queries whose range it touched. There is no nested collection-with-cards model (`DBCollection` is gone); `insert` takes metadata only. The Dexie store keeps a local snapshot plus an **outbox** of queued changes. These are synced to `CollectionsDB` (the HTTP client, `REMOTE_COLLECTIONS_API`) in the background and on the poll, but only while **`SYNC_ACTIVE`** (`sync-active.ts`) is true: `DataAccessConfig.syncEnabled$` (the apps pass `toObservable(computed(() => authService.hasAccess))`, i.e. signed in or auth off) and the device is online. While inactive no request is sent: changes wait in the outbox, and `loadCards` only remembers the collection. Turning active runs one sync pass, then the pending loads. The Dexie store's dependencies can be swapped through DI tokens: `COLLECTIONS_DEXIE`, `INDEXED_DB`, `SYNC_TRIGGERS` and `SYNC_ACTIVE`. Unsynced state is exposed through `cardSynced$` / `hasUnsyncedChanges$`. New mutations should go through the facade → `CollectionsApi` so they get queued in the outbox.
- **`feature-inputs`**: both apps create cards with `CardComposerComponent` (`<save-app-card-composer>`), the lib's only input component: type chips (`TYPE_OPTIONS`) + per-type fields, validators and value normalization in one component, type held in `InputsManagmentService` (the mobile ➕ cycles it). For KEY_VALUE and STORY it shows AI ghost text after the **value** from `CardSuggestService` (`POST api/Suggest`, debounced, cancelled by the next keystroke, never sent while `SYNC_ACTIVE` is false, i.e. signed out or offline) when the `ai` setting is on; Tab or Enter accepts it.
- **`feature-cards`**: each card type has a display component (`cardToComponentMap` in `registry/card-registry.ts`), loaded dynamically by `CardType`. **To add a card type**: add it to `CardType` in `contracts/schemas/card.yaml`, run `scripts/gen-schemas.sh`, then add it to the backend Domain `CardType` and to `cardToComponentMap` and the composer's `TYPE_OPTIONS` / validators / fields. Enums travel as their names, so order doesn't matter.
- **`feature-collections`**: desktop collection views and `CollectionSelectionService`.
- **`feature-chat`**: `vector-search` chat UI. It calls the RAG endpoint with `fetch` (not `HttpClient`) to read the stream, so it attaches the token itself. On mobile it must use `window.CapacitorWebFetch`: `CapacitorHttp` is enabled, and its patched `fetch` returns the whole body at once and drops the last event's terminating blank line.
- **`feature-security`**: `AuthService` (keycloak-js). On web it uses `check-sso`. On native it uses a custom-scheme redirect `com.aviv.saveapp:/auth` through `@capacitor/browser`, stores tokens in Capacitor secure storage, and requests `offline_access`. `authInterceptor` adds the bearer token. `KEYCLOAK_CONFIG.enabled=false` turns auth off on the client.
- **`feature-settings`**: the `<save-app-settings>` panel used by both apps (mobile Settings tab, desktop Settings side panel). Each app chooses its sections with `provideSettings({ sections })` in `app.config.ts` (web: `account`, `ai`, `appearance`; mobile adds `waves`, which the desktop doesn't have). `SettingsPreferences` holds non-theme preferences as localStorage-backed signals (`wavesEnabled`, `aiSuggestEnabled`, off by default); the theme stays in `ThemeService`. A new setting is a new `SettingsSection` + a `@case` in the template, listed only in the apps that support it.
- **`ui`**: shared presentational components and `ThemeService`.
- **Apps**: `save-app-web` (desktop view; environment files are swapped per build configuration) and `save-app-mobile` (`mobile-view-modern/*` components, swipe directive; `environments.ts` points at the Tailscale host `jellyfish.saola-agama.ts.net`). The native Android code is in `apps/save-app-mobile/android`. `ShareReceiverActivity.java` does **not** call the API. It queues the shared text in `ShareQueue` (native SharedPreferences), which works offline and needs no token. `ShareInboxService` (`apps/save-app-mobile/src/app/share/`) drains that queue through the `ShareInbox` Capacitor plugin (`getPending` / `remove`, registered in `MainActivity`). It runs after `auth.init()`, on resume, and once the inbox is known, and stores each item as a normal `facade.createCard(inboxId, …)` that goes through the outbox. This happens whether or not anyone is signed in. Signing in turns `SYNC_ACTIVE` on, which runs a sync pass (native login finishes without a page reload). Shares reach the server only when the app next opens or resumes.

## Gotchas / known quirks

- **Open bug (planned for a separate PR): switching users on one device mixes their data.** Logout clears only the Keycloak tokens. The Dexie DB (`CollectionsUI`) and its outbox aren't tied to a user and are never cleared. If user A signs out and user B signs in, A's queued changes, including items shared while signed out (they land in A's local inbox), are uploaded with B's token. Cards for A's collections are silently dropped: `CreateCardAsync` no-ops on a collection B can't see but still returns 201. A's offline-created collections are created in B's account. B can also briefly see A's local data before the first sync. Planned fix: on logout, upload the outbox while the token is still valid, then clear Dexie. On login, clear local data if the token's `sub` differs from the stored collections' `userId`. Clearing must include `meta.watermark`, or the next user's first pull is a delta from A's version instead of a reset. Decide whether logout with unsynced changes should warn or discard. Same-user sign-out/sign-in works correctly.

- **Init scripts don't rerun.** Roles, schemas and grants come only from `Postgres/init` on a fresh volume. A DB created before it has its tables in `public` and no `collections_service` role, so the service can't log in: reset the volume. Running the service against a bare DB as a superuser still works (EF creates the `collections` schema, `views.sql` creates `collections_read`), but then there are no roles or grants. `collections_service` can't create schemas or anything in `public`; like every role it can still create temp tables (Postgres's default `TEMP` for `PUBLIC`).
- `scripts/check-db-contracts.sh` (needs a running DB, so `gen-schemas.sh` doesn't call it) diffs the live `collections_read` columns against `contracts/db/collections_read.yaml`. Run it after changing a view.
- **The version/tombstone triggers are invisible to EF.** They live in `CollectionsDB/Persistence/Sql/sync_versioning.sql` (run after `Migrate()` at every startup, under an advisory lock), so EF model changes never touch them and they fire for `ExecuteUpdate`/`ExecuteDelete` and raw SQL too. Give any new versioned table the same triggers there.
- Card order is `Card.rank`; both stores and the server sort by `(rank, id)` in code unit order. If neighbours tie (two devices appended at once) or lack a rank, `reorderCards` re-ranks the whole list.
- The `save-app-web` `test` target points at `apps/collections-mobile/jest.config.ts`, which doesn't exist. Use the per-lib test targets.
- `nx.json` uses the `nx-cloud` runner and contains an access token.
- CORS origins are defined in two places in the gateway (`spring.cloud.gateway…globalcors` and `app.cors.allowed-origins`), plus the Keycloak realm's redirect URIs. Update all of them when you add a frontend origin.
- `CollectionsDB/appsettings.json` defaults point the embeddings at Docker Model Runner (`localhost:12434`) and both LLM sections at a local Ollama (`localhost:11434`). Under Aspire, env vars override them to point at the Ollama container.

## Documentation rule

Each project has a README covering its architecture and data models: [SaveApp-UI](SaveApp-UI/README.md), [SaveAppGateway](SaveAppGateway/README.md), [CollectionsDB](CollectionsDB/README.md) and [SaveApp.AppHost](SaveApp.AppHost/README.md). The root [README.md](README.md) links to all of them.

**After every significant change, update the affected README(s) and this CLAUDE.md in the same change.** Significant means a new or changed data model, entity or DB column; a new or changed API endpoint or contract; a new service, library or project; changes to the request or auth flow, the sync behavior, or a card type; and new required configuration or env vars. Keep the Mermaid diagrams accurate, and keep the explanations short: only the important models and architecture. If you add a new project, give it a README and link it from the root README.

## Conventions

- Commit messages use Conventional Commits (`feat:`, `fix:`, `refactor:`, …). See `CONTRIBUTING.md`.
- Keep PRs focused, and check that changes work on **both** desktop and mobile.
- **Delete a worktree once its PR is merged.** Worktrees under `.claude/worktrees/` each carry a copy of the Gradle projects and often a ~800 MB `node_modules`, which slows VS Code down. When a worktree's PR shows `MERGED` (`gh pr list --head <branch> --state all`), run `git worktree remove <path>`, delete the local branch, and run `git worktree prune`. Before removing one, check `git status --short` and `git log @{u}..HEAD`. If it has uncommitted, untracked or unpushed changes, **don't delete it**: show the user what they are and wait for them to decide.
- **Mobile: every data change goes through the Angular app.** Native/Capacitor code (Java, Capacitor plugins) must never call the backend directly: it passes data to the Angular app, which saves it through `CollectionsFacade` → `CollectionsApi`, so it lands in the local store and outbox (offline support, ranks, auth).
- Angular: standalone components, `inject()`, signals and RxJS. Libs are imported through the `@save-app/*` path aliases (`tsconfig.base.json`), never through relative paths across libs.
- **Keep large files from growing with generic helpers.** Don't add utilities such as timeouts, retries or error formatting to big files like `dexie-collections-db.ts`. First look for an existing solution (an rxjs operator such as `timeout`/`retry`, Angular or Dexie APIs, or an existing util). If you still need a helper, put it in its own small util file next to the code that uses it (e.g. `libs/data-access/src/lib/sync-utils.ts`) and import it.
