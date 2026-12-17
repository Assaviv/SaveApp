# CollectionsDB (CollectionsService)

The ASP.NET Core 10 backend. It stores users' collections and cards in Postgres, embeds each card with pgvector, and answers chat questions with RAG through a local Ollama model.

## Layout

| Path | What it is |
|---|---|
| `src/` | The service (`CollectionsService.csproj`, assembly `CollectionsService`, namespaces `CollectionsDB.*`) |
| `tests/` | `CollectionsService.Tests` (unit, no Docker) and `CollectionsService.IntegrationTests` (Testcontainers Postgres) |
| `CollectionsService.slnx`, `dotnet-tools.json`, `Dockerfile.postgres` | Shared: the solution, the `dotnet-ef` tool manifest, and the pgvector Postgres image |

## Architecture

```mermaid
flowchart TD
    GW[SaveAppGateway] -->|"X-Profile header"| C

    subgraph Api
        C["CollectionsController<br/>/api/Collections"]
        R["RAGController<br/>/api/RAG"]
        SG["SuggestController<br/>/api/Suggest"]
        CU["CurrentUser (SaveApp.Users)<br/>(reads X-Profile; none → 401)"]
    end

    subgraph Application
        CSvc[CollectionsService]
        RSvc[RagService]
    end

    subgraph Persistence
        Repo[EfCollectionsRepository]
        Ctx["CollectionsDBContext<br/>per-user query filters"]
    end

    subgraph Services
        Emb["EmbeddingService<br/>/v1/embeddings"]
        Llm["OllamaCardAnswerService<br/>streaming chat"]
        Sug["OllamaCardSuggestService<br/>card value completion"]
    end

    C --> CSvc --> Repo --> Ctx --> PG[("Postgres + pgvector")]
    R --> RSvc --> Repo
    RSvc --> Llm --> OL[Ollama]
    CSvc --> Emb --> OL
    SG --> Sug --> OL
    Repo -->|query embedding| Emb
    CU -.->|UserId| Ctx
```

Layers: **Api** (controllers, `CollectionMapper`), then **Application** (use cases), then **Persistence** (EF Core). The `Services/` layer wraps the AI calls.

**Wire DTOs are generated.** They live in the `SaveApp.Contracts` project ([`../contracts/dotnet`](../contracts/README.md), a `ProjectReference`): `NSwag.MSBuild` turns `contracts/collections-api.yaml` into C# (namespace `SaveApp.Contracts`, in its `obj/`, not committed) on build. The Domain uses the generated `CardType` and `CollectionKind` enums. `CollectionMapper` / `SyncMapper` map them to the Domain classes (the EF entities), enums by name. Enums travel as strings (`JsonStringEnumConverter`). `CurrentUser` reads `X-Profile` into the generated `UserProfile`. `POST api/RAG/search` binds its bare JSON string body to a `string`.

## Data model

```mermaid
erDiagram
    collections ||--o{ cards : contains
    cards ||--o| card_embeddings : "has (cascade)"
    user_versions ||--o{ collections : "stamps version"
    user_versions ||--o{ cards : "stamps version"
    user_versions ||--o{ tombstones : "stamps version"
    collections ||--o{ outbox : "event per write (trigger)"
    cards ||--o{ outbox : "event per write (trigger)"

    collections {
        string Id PK "client-generated GUID (36 chars)"
        string UserId "owner, index with version"
        string Title
        string Description
        string Emoji
        string Kind "NORMAL|INBOX, one INBOX per user (partial unique index)"
        long Ordinal "identity, insertion order, sent to clients"
        long version "per-user counter, set by trigger, index with UserId"
        timestamptz created_at "client's create time if not in the future, else now()"
        timestamptz updated_at "last write, set by the version trigger"
    }
    cards {
        string Id PK "GUID"
        string CollectionId FK
        string UserId "shadow property, denormalized owner"
        string Key
        jsonb Value "any JSON shape"
        string CardType "SUBJECT|STORY|KEY_VALUE|CHECKBOX|LINK|IMAGE|AUDIO"
        bool IsFavorite
        bool IsArchived
        string Rank "fractional index, COLLATE C, index with CollectionId"
        long version "per-user counter, set by trigger, index with UserId"
        timestamptz created_at "client's create time if not in the future, else now()"
        timestamptz updated_at "last write, set by the version trigger"
    }
    card_embeddings {
        string CardId PK,FK
        string UserId "shadow property, denormalized owner, indexed"
        vector Embedding "vector(768)"
    }
    user_versions {
        string user_id PK "raw SQL, not an EF entity"
        long version "last version handed out"
        long purged_before "highest tombstone version purged, default 0"
    }
    tombstones {
        long id PK "bigserial"
        string UserId "owner, index with version"
        string kind "card|collection (CHECK)"
        string entity_id
        string collection_id "cards only"
        long version
        timestamptz deleted_at "default now(), drives the purge"
    }
    outbox {
        long id PK "bigserial, relay order"
        uuid event_id "gen_random_uuid()"
        string user_id "owner, from the source row"
        string type "CollectionsEventType name, e.g. CARD_MOVED"
        string entity_id
        long version "the change's sync version (= tombstone's for deletes)"
        jsonb payload "CardResponse | CollectionMetadataResponse | DeletedResponse"
        bool value_omitted "card value stripped (data: media or > 256 KB)"
        timestamptz created_at
    }
```

All of these tables live in the Postgres schema `collections` (`HasDefaultSchema`, EF history in `collections."__EFMigrationsHistory"`), owned by the `collections_service` login role the service connects as. The Postgres is shared with other services; each writes only its own schema, and none reads another's tables. The one exception is the **read views** in schema `collections_read` (`Persistence/Sql/read_views.sql`): `collections_v1` and `cards_v1`, `security_barrier` views that keep only the rows of `current_setting('app.user_id', true)` (none when it isn't set) and never expose an IMAGE/AUDIO value. Reader roles (group `shared_reader`, e.g. AnalyticsService's `analytics_service`) may `SELECT` them and nothing else; the init script's default privileges grant that. A view is a contract: add columns at the end only, or ship a `*_v2`.

- **Multi-tenancy.** Global query filters on all four tables (`collections`, `cards`, `card_embeddings`, `tombstones`) restrict every query to `ICurrentUser.UserId`. `SaveChanges` stamps the owner on new rows. Repositories never filter by user.
- **Background work.** `CurrentUser` (shared `SaveApp.Users` project) also implements `IUserContext`. Code without an HTTP request (future Kafka consumers) creates a DI scope and calls `Set(userId)`, so the same query filters apply.
- **Inbox.** Each user has one inbox (`Kind = INBOX`). Its ID is a deterministic UUIDv5 of the user ID (`Domain/Collections/InboxId.cs`). `EnsureInboxAsync` creates it lazily on a sync reset (`GET api/Sync/changes?since=0`); every device starts with one, so a delta never needs the check. The inbox is returned first and can't be deleted (DELETE is a no-op returning 204, so the client outbox doesn't get stuck). The `Kind` value sent by the client is ignored.
- **Card order.** Cards sort by `(Rank, Id)` with byte order (`COLLATE "C"`). Ranks are fractional-index keys, always picked by the client and stored as sent; the server never generates one. Content updates never change them, only create and move.
- **Embeddings** are kept in a separate table, so ordinary reads don't load the vectors. The embedded text (`Card.ToText()`, also what the answer prompt gets) is `"{Key}: {Value}"`, except for media cards, whose values hold base64 data URLs: an `IMAGE` is only its key, and an `AUDIO` card is its key plus the `artist` and `album` of its `AudioCardValue` when present (`"Song · Artist · Album"`, never `src` or `cover`). If embedding fails, the error is logged and the card is still saved without a vector. Each row carries its owner's `UserId`, so search reads only that user's rows through the `UserId` index and ranks them exactly by cosine distance (no vector index).
- **Sync versions.** Every insert or update of a collection or card gets the next value of its owner's counter (`user_versions`) in `version`, and every delete (cascades included) writes a `tombstones` row with its own version. So "what changed since V" is `version > V` on the three tables. Taking the counter row lock serializes one user's writes until commit, so commit order equals version order. `version` is read-only for EF (read back with `RETURNING`).
- **Timestamps.** Collections and cards have `created_at` and `updated_at` (for analytics). On create the server keeps the client's `createdAt` when it is present and not in the future (a card made offline or shared while signed out keeps the device time, since the outbox replays the original request), else the column default `now()`. Updates never write `created_at` (EF after-save behavior `Ignore`). `updated_at` is stamped by the same `stamp_version` trigger as `version`, so moves, `ExecuteUpdate` and raw SQL count too; it is read-only for EF, like `version`.
- **Event outbox.** Every insert, update, move and delete of a collection or card (cascades included) inserts one `collections.outbox` row in the same transaction: `AFTER INSERT OR UPDATE` triggers in `Persistence/Sql/outbox.sql` (`CARD_CREATED` / `CARD_UPDATED` / `CARD_MOVED` when `CollectionId` or `Rank` changed, `COLLECTION_CREATED` / `COLLECTION_UPDATED`), and the tombstone functions for `CARD_DELETED` / `COLLECTION_DELETED` (same version as the tombstone). A collection delete removes its cards first (`collections_delete_cards`, `BEFORE DELETE`), so every `CARD_DELETED` has a lower version than the `COLLECTION_DELETED`. The payload is built with explicit keys by plain SQL functions (`card_payload`, `collection_payload`, `deleted_payload`) in the contract shapes; `event_value` drops `data:` media (an IMAGE string, an AUDIO `src`/`cover`) and any value over 256 KB, and `value_omitted` flags it. Not an EF entity (no query filters): the relay (06/03) reads it across users and deletes what Kafka acknowledged. Until then it only grows.
- **Gotcha: the triggers are invisible to EF.** `user_versions`, `next_user_version()`, the `BEFORE INSERT OR UPDATE` trigger (`stamp_version`) and the `AFTER DELETE` triggers (`write_card_tombstone`, `write_collection_tombstone`) are raw SQL in `Persistence/Sql/sync_versioning.sql` (every name schema-qualified, so they work whatever the `search_path`), not in a migration. `Persistence/SqlScripts.cs` (`ApplySqlScripts()`, called from `Program.cs`) runs every embedded `Persistence/Sql/*.sql` file after `Migrate()` on each startup, straight on the connection (not `ExecuteSqlRaw`, which would choke on `{` `}` in a literal), so regenerating `InitialCreate` can't drop them; keep the files idempotent (they run in name order: `outbox.sql`, `read_views.sql`, then `sync_versioning.sql`). EF doesn't know about them, so they also fire for `ExecuteUpdate/ExecuteDelete` and raw SQL. Give any new versioned table the same triggers there.
- **Tombstone purge.** `TombstonePurgeService` (a `BackgroundService`, shortly after startup and then every `Sync:TombstonePurgeInterval`, default 1 day) deletes tombstones whose `deleted_at` (indexed) is older than `Sync:TombstoneRetentionDays` (default 90) in one set-based raw SQL statement for all users, and raises each affected user's `user_versions.purged_before` to the highest version it deleted. It is a system job with no current user, so it bypasses the query filters on purpose.
- Migrations are in `Persistence/Migrations` and run automatically at startup.

## Sync

`GET /api/Sync/changes?since=V&limit=500` returns what changed for the user after version `V`: collections (`CollectionMetadataResponse`, no `cards` field), cards (a flat list, each with its `collectionId`) and deletions (`tombstones`), each with its `version`. The three tables share one counter, so the rows merge into one list in version order, cut at `limit`. Collections carry their `ordinal` (server insertion order), so every device shows them in the same order. `since=0` is a reset: the current counter and every collection (ordered by `ordinal`), no cards: those load per collection on first open (`GET api/Collections/{id}`). This is the only way a client lists collections (`GET api/Collections` was removed); its sync pass pulls these pages after uploading its outbox. A `since` below the user's `purged_before` gets the same reset answer, since some of the deletions it would need are gone.

```mermaid
sequenceDiagram
    participant Client
    participant Sync as SyncController
    participant DB as Postgres
    Client->>Sync: GET /api/Sync/changes?since=V&limit=500
    opt V = 0
        Sync->>DB: EnsureInbox
    end
    Sync->>DB: BEGIN ISOLATION LEVEL REPEATABLE READ
    Sync->>DB: counter + purged_before
    alt V = 0 or V < purged_before
        Sync->>DB: every collection (reset: true)
    else
        Sync->>DB: collections / cards / tombstones where version > V (limit + 1 each)
    end
    Sync->>DB: ROLLBACK (read-only)
    Sync-->>Client: { version, hasMore, reset, collections, cards, deleted }
    Note over Client: store version, call again with since=version while hasMore
```

All reads run in one `REPEATABLE READ` snapshot: separate `READ COMMITTED` statements could miss a row that commits between them, and the returned `version` would then skip it for good.

## RAG flow

```mermaid
sequenceDiagram
    participant UI
    participant RAG as RAGController
    participant Repo
    participant Ollama
    UI->>RAG: POST /api/RAG/search  "query" (bare JSON string)
    RAG->>Ollama: embed "search_query: ..."
    RAG->>Repo: cosine distance <= 0.5, nearest 3
    RAG-->>UI: event: cards  [CardResponse...]
    RAG->>Ollama: stream answer (system prompt + numbered memories)
    loop each chunk
        RAG-->>UI: event: token
    end
    RAG-->>UI: event: done   (or event: error)
```

## API

Collection and card responses carry `version`, `createdAt` and `updatedAt`; collection responses also carry `ordinal`. Create requests (`CreateCollectionRequest`, `CardRequest` on POST) take an optional `createdAt` (see Timestamps above). No response exposes `UserId`.

| Method | Route | Notes |
|---|---|---|
| GET | `/api/Sync/changes?since=V&limit=500` | Delta sync (see [Sync](#sync)). There is no collection list endpoint: clients get collection metadata (each with its `kind`) from `since=0` and from later deltas. |
| GET / PUT / DELETE | `/api/Collections/{id}` | `id` must be 36 characters. GET returns all of the collection's cards in `(Rank, Id)` order; a client uses it to load a collection the first time it is opened (no paging). PUT takes `{ title, description, emoji }` and updates only those fields (never cards; a `cards` field in the body is ignored); 404 if the collection doesn't exist. |
| POST | `/api/Collections` | Create a collection from `{ id, title, description, emoji }` (metadata only; cards go through `…/Cards`). The client supplies the `id`. Idempotent: an existing `id` is a no-op (201, the body echoes the request with `version`/`ordinal` 0), so outbox replays never fail. |
| POST / PUT / DELETE | `/api/Collections/{id}/Cards` | DELETE takes the body `{ cardId }`. POST is idempotent on the card `id` and stores the client's `rank`. PUT updates content only and keeps the card's `Rank`. |
| POST | `/api/Collections/{targetId}/Cards/{cardId}/move` | Body `{ rank }` (required). Moves a card to `rank` in the target. Same collection + rank = reorder. The card keeps its ID and embedding. Idempotent. 404 if the card or the target isn't visible to the user. |
| GET | `/health` | Liveness check used by the AppHost. |
| POST | `/api/RAG/search` | Server-sent events (SSE) stream, see above. |
| POST | `/api/Suggest` | AI completion of a card's value being typed (never the key). Body `{ cardType, key, value, collection?: { title, description, examples: [{ key, value }] } }` → `{ text }`: the text to append (a continuation, or the whole value when it is empty). `examples` are the collection's latest cards, so the model copies their style and topic. KEY_VALUE and STORY only; 400 when key and value are both blank, or the value has a line break or is longer than `Suggest:MaxValueChars`; 503 when Ollama fails or times out (30 s). The context is cut, not rejected: the key, title, description and each example to their `Suggest:*` limits, and examples beyond `Suggest:MaxExamples`. Reads no stored data (the client sends the collection context). `OllamaCardSuggestService` uses the answer model with the same `num_ctx` (no reload) and puts the typed text last in the prompt, so Ollama reuses its cached prefix while the user types. A client that aborts the request also stops generation. |

Calling the API directly needs an `X-Profile: {"id":"…","name":"…"}` header. Without it, DB access throws `Unauthorized`.

## Run

From `src/`:

```bash
dotnet run                     # Swagger UI at /swagger (Development): it serves contracts/collections-api.yaml itself
dotnet tool restore && dotnet ef migrations remove && dotnet ef migrations add InitialCreate -o Persistence/Migrations --namespace CollectionsDB.Persistence.Migrations
```

There is one squashed `InitialCreate`, regenerated on a schema change (no production yet). `--namespace` is needed because the project has no `RootNamespace` (EF would use `CollectionsService.…`). Upgrade rules per layer: [contracts/README.md](../contracts/README.md#upgrade-rules-one-per-layer).

Telemetry comes from `builder.AddServiceDefaults()` ([SaveApp.ServiceDefaults](../SaveApp.ServiceDefaults/README.md)): ASP.NET Core, HttpClient, Npgsql and runtime traces/metrics, exported over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. Each answer adds an `llm.answer` span with Ollama's timings (`llm.load_ms`, `llm.prompt_eval_ms`, `llm.prompt_tokens`, `llm.eval_ms`, `llm.eval_tokens`, `llm.first_token_ms`) and logs the same numbers.

`LlmWarmupService` loads the answer model in the background at startup (and evaluates the system prompt), so the first search doesn't pay the load. Requests send `keep_alive="-1m"` (Ollama rejects the bare string `"-1"`) and a fixed `num_ctx` (default 4096); the warm-up sends the same `num_ctx`, because Ollama reloads the model when it changes. All constant instructions live in the system prompt, which Ollama keeps cached, so each search only evaluates the memories and the question. A failed warm-up is only logged.

Outside Aspire, point `CollectionsDB:ConnectionString` at any Postgres with pgvector. As a superuser on a bare DB, EF creates the `collections` schema itself (no role then); against a DB from the AppHost's init script, log in as `collections_service`.

Configuration: `CollectionsDB:ConnectionString`, `Embedding:Endpoint|Model`, and one section per LLM service, validated at startup:

| Section | Options class | Keys |
|---|---|---|
| `Answer` | `AnswerOptions` | `Ollama:*` (below), `MaxCardChars` (default 3000: each card's text in the prompt is cut there and marked `…`, so three cards fit a 4096-token context; on the CPU-only host a full-length card adds ~30 s of prompt reading) |
| `Suggest` | `SuggestOptions` | `Ollama:*` (timeout 30 s), `MaxValueChars` (1000), `MaxKeyChars` (100), `MaxTitleChars` (100), `MaxDescriptionChars` (300), `MaxExamples` (3), `MaxExampleChars` (200) |

`Ollama:*` is the shared `OllamaChatOptions` type: `Endpoint`, `Model`, `ContextTokens` (4096), `KeepAlive` (`-1m`), `Timeout`. The two services never reference each other, so either can point at its own Ollama server. On one shared server, keep `Model`, `ContextTokens` and `KeepAlive` equal, or Ollama reloads the model between them; the AppHost sets both sections' `Endpoint` and `Model` from the same values, and the other keys keep their equal defaults. `appsettings.json` holds only `Endpoint` and `Model`; every other key falls back to the defaults above. Aspire sets these as environment variables (`Answer__Ollama__Endpoint`, …).

## Tests

```bash
dotnet test                                        # from CollectionsDB/: both projects (needs Docker)
dotnet test tests/CollectionsService.Tests         # unit tests only: no Docker, ~1 s
```

### Unit tests (`tests/CollectionsService.Tests`)

xUnit + NSubstitute; no Postgres, Ollama or Docker. Repositories and `ICollectionsService` / `IRagService` are substitutes; `EmbeddingService` and the two Ollama services run for real against `Support/FakeHttpHandler` (records each request) and `Support/Ollama` (builds Ollama's NDJSON chat stream); controllers are created directly, and `RAGController` writes its SSE stream into a `MemoryStream`.

| Folder | Covers |
|---|---|
| `Domain/` | `Card.ToText()` (no base64 for IMAGE/AUDIO), the blank-id Guid, `InboxId` (checked against Python's `uuid5`) |
| `Application/` | `SyncService` paging logic, `CollectionsService` (Kind never from the client, inbox can't be deleted, card saved when embedding fails) |
| `Api/` | Controllers' status codes and validation, the RAG SSE stream (event order, AUDIO `src` dropped, `error` event, quiet client abort), mappers (`CurrentUser` / `X-Profile` parsing is tested in `SaveApp.Users`) |
| `Services/` | Embedding request shape and prefixes, LLM prompts and request options, `Clean`, `TextLimits`, options validators |

### Integration tests (`tests/CollectionsService.IntegrationTests`)

Testcontainers starts one Postgres for the run, set up like the AppHost's: the `postgres-vector:latest` image (build it as in [SaveApp.AppHost](../SaveApp.AppHost/README.md); override with `COLLECTIONS_TEST_POSTGRES_IMAGE`) and the AppHost's own `Postgres/init/10-collections.sh`, so the service runs as the least-privilege `collections_service` role. `Support/PostgresFixture` applies the migrations and `Persistence/Sql/*.sql` as that role, like `Program.cs`. The database is never reset between tests: each test uses fresh user ids, and the tenant query filters keep them apart. Embeddings come from `Support/FakeEmbeddingHandler`, a deterministic bag-of-words vector (768 dims), so texts sharing words are close and texts sharing none are at cosine distance 1.

| Folder | Covers |
|---|---|
| `Persistence/SchemaTests` | The service role (not superuser, can't write outside its schema), tables only in `collections`, no pending migration, idempotent SQL scripts and their triggers |
| `Persistence/TenancyTests` | Owner stamping and the query filters: another user can't read, change, move, delete or add to a user's data, nor reach their embeddings in search |
| `Persistence/CollectionsRepositoryTests` | Idempotent creates, `(Rank, Id)` byte order (`COLLATE "C"`), update keeps rank, move keeps id and embedding, cascades, one inbox per user, pgvector search (nearest first, ≤ 0.5, top 3) |
| `Persistence/SyncVersioningTests` | Per-user version counter from the triggers (`ExecuteUpdate`/`ExecuteDelete` included), tombstones (cascaded cards too), reset vs delta, paging through `SyncService`, inbox on `since=0`, purge and `purged_before` forcing a reset |
| `Persistence/OutboxTests` | One outbox event per write with its type, entity and version (moves, cascades: card deletes before the collection's), delete version = tombstone version, versions increasing per user, `data:` media and > 256 KB values left out with `value_omitted`, payload keys and types of `CardResponse` / `CollectionMetadataResponse` / `DeletedResponse`, nothing on rollback, idempotent rerun |
| `Api/TimestampTests` | `createdAt` keeps a past client time and falls back to server time when missing or in the future; PUT and move bump `updatedAt` but never `createdAt`; both reach `GET api/Sync/changes` |
| `Api/ApiTests` | The real `Program.cs` through `WebApplicationFactory` (`Support/ApiFactory`, fake embeddings and Ollama, background jobs removed): first sync, create → delta → delete round trip, enums as names, move, 404 for another user, inbox delete, RAG search over SSE |

CI: the `.NET` jobs of [`.github/workflows/verify.yml`](../.github/workflows/verify.yml) run both projects on every PR and push to `main` that touches `CollectionsDB/`, `contracts/`, `SaveApp.ServiceDefaults/` or the AppHost's Postgres init script. The integration job builds `postgres-vector` from `Dockerfile.postgres` first (layers cached in the GitHub Actions cache).

If Testcontainers fails to pull `testcontainers/ryuk` with "unauthorized", your Docker config holds stale Docker Hub credentials: `docker login` again, or `docker pull testcontainers/ryuk:0.14.0` once with the CLI.
