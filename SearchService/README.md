# SearchService

Answers the chat (`POST api/RAG/search`) from its own search index: one row per card with its vector. The index's only input is CollectionsService's Kafka events, so this service never calls CollectionsService or reads its data, and search works while CollectionsService is down. A new or changed card can be found shortly after it is saved, once its event is embedded.

## Search and answer

```mermaid
sequenceDiagram
    participant UI
    participant RAG as RAGController
    participant Svc as RagService
    participant PG as search.cards
    participant Ollama
    UI->>RAG: POST /api/RAG/search "question" (bare JSON string)
    RAG->>Svc: search (no user: 401)
    Svc->>Ollama: embed "search_query: ..."
    Svc->>PG: the user's cards, cosine distance <= 0.5, nearest 3
    RAG-->>UI: event: cards [CardResponse...]
    RAG->>Ollama: stream answer (system prompt + numbered cards)
    loop each chunk
        RAG-->>UI: event: token
    end
    RAG-->>UI: event: done (or event: error)
```

- An empty question is a 400. The user is read before the stream starts, so a missing one is still a 401.
- **Uploaded media is not in the `cards` event**, because Kafka events leave it out. The UI takes those thumbnails from its local store.
- `CardText` is what gets embedded and what the answer prompt shows: `"{Key}: {Value}"`, only the key for an IMAGE, and `"Song · Artist · Album"` for an AUDIO card.
- When the client disconnects, the search and the generation stop. Under Aspire the endpoint is unproxied for this: Aspire's proxy doesn't pass the disconnect on.
- `LlmWarmupService` loads the answer model and evaluates the system prompt at startup. If that fails it is only logged, and the first search loads the model.
- Each answer adds an `llm.answer` span with Ollama's timings and logs the same numbers.

## Event flow

```mermaid
flowchart LR
    CS["CollectionsService<br/>(CAP outbox)"] --> K[("Kafka<br/>collections.events.v1")]
    K -->|"group search.v1"| CAP["CAP consumer"]
    CAP -->|"1. store message"| R[("search.received")]
    CAP -->|"2. handle"| H["CardEventsSubscriber<br/>sets the event's user"]
    H --> I["CardIndex"]
    I -->|"only if the text changed"| E["EmbeddingService"] --> OL["Ollama<br/>nomic-embed-text"]
    I -->|"one guarded upsert"| C[("search.cards")]
    R -.->|"failed: retry every 60 s, ~1 day"| H
```

| Event | What happens |
|---|---|
| `CARD_CREATED`, `CARD_UPDATED`, `CARD_MOVED` | Skipped if the stored version is the same or newer. If the card's text (`CardText`) is unchanged, the stored vector is reused; otherwise the text is embedded. Card, vector and version are written in one upsert. |
| `CARD_DELETED` | The row becomes a tombstone. Never calls the embedder. |
| Anything else, unknown types included | Acknowledged and skipped. A deleted collection's cards each have their own `CARD_DELETED`. |

Events can arrive twice and in any order ([consumer rules](../contracts/README.md#events)). Every upsert therefore ends with `WHERE cards.version < excluded.version`. That guard decides, not the earlier read, which another event can overtake.

## Data model

Schema `search`, owned by the role `search_service`, which can read no other schema.

```mermaid
erDiagram
    cards {
        text user_id PK
        text card_id PK
        bigint version "last applied event version"
        jsonb card "CardResponse from the event, null for a tombstone"
        vector embedding "vector(768), null for a tombstone"
        timestamptz deleted_at "set for a tombstone only, partial index"
    }
```

- A check constraint allows a card with its vector, or a tombstone, and nothing in between.
- A query filter on `ICurrentUser.UserId` scopes every EF query. The consumer calls `IUserContext.Set(userId)` first, in the message's own DI scope.
- There is no vector index: a search scans one user's rows.
- `received`, `published` (unused) and `lock` in the same schema are CAP's.
- `TombstonePurgeService` deletes tombstones older than `Search:TombstoneRetentionDays` once a day. The minimum is 90, set by the event contract.

## Failures

When the handler throws, CAP tries the message 3 times in a row, then moves on to the next one. The failed message waits in `search.received` and is retried every 60 seconds, starting about 4 minutes after it arrived. After 1,440 tries (about a day) it stays `Failed` for 90 days, an error is logged and the counter `search.events.gave_up` (meter `SearchService.Events`) goes up. A message that isn't valid JSON is `Failed` at once.

Fix the cause, then requeue:

```sql
UPDATE search.received SET "Retries" = 0 WHERE "StatusName" = 'Failed';
```

Things about CAP that are easy to break:

- **A handler must not throw `OperationCanceledException`.** CAP marks that message `Succeeded`, and `HttpClient` throws it on a timeout. `CardEventsSubscriber` turns it into a `TimeoutException`.
- **The handler takes `JsonElement`, not `CollectionsEvent`.** CAP gives up at once on a message it can't deserialize, and a new event type would be one.
- **Messages are handled one at a time, on the consumer thread.** Three embedding timeouts (60 s each) must stay under Kafka's 5-minute `max.poll.interval.ms`.
- **CAP's consumer needs CAP's headers** (`cap-msg-id`, `cap-msg-name`). It re-reads a message without them forever, so don't produce test messages by hand (e.g. in Kafka UI) without them.

## Limits

- Kafka keeps events for 7 days. A card last changed before that is missing if the service starts next to existing data. It returns at its next change.
- Reset the Postgres and Kafka volumes together. Old events replayed into a new database can bring deleted cards back.
- nomic-embed-text reads at most 2,048 tokens, so only the start of a long card can be found.

## Run

Under Aspire it starts as `search-service` on port 5058, after `collections-service` and once both models are pulled. The gateway sends `/api/RAG/**` here. A direct call needs an `X-Profile: {"id":"…","name":"…"}` header.

| Setting | Meaning |
|---|---|
| `SearchDB:ConnectionString` | Postgres, as `search_service` |
| `ConnectionStrings:kafka` | Kafka bootstrap servers |
| `Embedding:Endpoint`, `Embedding:Model` | OpenAI-compatible embeddings endpoint |
| `Answer:MaxCardChars` | Each card's text in the prompt is cut there (default 3000), so three cards fit the 4096-token context |
| `Answer:Ollama:*` | The shared [`OllamaChatOptions`](../SaveApp.Llm/README.md). On one Ollama server, keep `Model`, `ContextTokens` and `KeepAlive` equal to CollectionsService's `Suggest:Ollama` |
| `Search:TombstoneRetentionDays` | Default and minimum 90 |

There is one squashed `InitialCreate`. On a schema change, regenerate it from `CollectionsDB/` (where the `dotnet-ef` manifest is):

```bash
dotnet ef migrations remove --force --project ../SearchService/src
dotnet ef migrations add InitialCreate -o Persistence/Migrations --project ../SearchService/src
```

## Tests

```bash
dotnet test SearchService/tests/SearchService.Tests              # unit, no Docker
dotnet test SearchService/tests/SearchService.IntegrationTests   # Docker + postgres-vector:latest
```

- **Unit:** card text per type, which event types are handled or skipped, the embedding request, the SSE stream, the answer prompt, `AnswerOptions` validation.
- **Integration:** Postgres with the AppHost's real init scripts, as `search_service`. `CardIndexTests` applies events built by CollectionsService's own `CollectionsEventFactory` and `EventJson`. `KafkaTests` runs both services' real `Program.cs` around a real Kafka: events published before the first start, embedder timeouts, retries, an unknown type and broken messages. `RagApiTests` calls `POST api/RAG/search` on the real `Program.cs` with a fake embedder and Ollama: ranking, limits, another user's cards, deleted cards, 401, 400 and an Ollama failure.
