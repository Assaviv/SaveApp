# SearchService

Answers the chat (`POST api/RAG/search`). It embeds every card from CollectionsService's Kafka events and stores only the vectors. A new or changed card can be found shortly after it is saved, once its event is embedded.

## Search and answer

```mermaid
sequenceDiagram
    participant UI
    participant RAG as RAGController
    participant S as CardSearch
    participant PG as Postgres
    participant Ollama
    UI->>RAG: POST /api/RAG/search "question" (bare JSON string)
    RAG->>S: search (no user: 401)
    S->>Ollama: embed "search_query: ..."
    S->>PG: search.card_embeddings: cosine distance <= 0.5, nearest 3
    S->>PG: collections_read.cards_v1: those cards by id
    RAG-->>UI: event: cards [CardResponse...]
    RAG->>Ollama: stream answer (system prompt + numbered cards)
    loop each chunk
        RAG-->>UI: event: token
    end
    RAG-->>UI: event: done (or event: error)
```

- The view is the only place this service reads card data. The cards are shown as they are now, and a card that is gone is left out.
- **Uploaded media is not in the `cards` event** (`value_without_media`). Image links, artist and album are.
- `CardText.ToText()` is what gets embedded and what the answer prompt shows: `"{Key}: {Value}"`, only the key for an IMAGE, and `"Song · Artist · Album"` for an AUDIO card.
- When the client disconnects, the answer stops. Under Aspire the endpoint is unproxied for this: Aspire's proxy doesn't pass the disconnect on.
- `LlmWarmupService` loads the answer model and evaluates the system prompt at startup. If that fails it is only logged, and the first search loads the model.
- Each answer adds an `llm.answer` span with Ollama's timings (`llm.load_ms`, `llm.eval_tokens`, …) and logs the same numbers.

## Applying events

```mermaid
flowchart TD
    K[("Kafka<br/>collections.events.v1")] -->|"group search"| A["CardEmbedder applies the event"]
    A -->|"applied, old or not a card event"| C[commit]
    A -->|fails| H{"check: embed a short text,<br/>SELECT 1"}
    H -->|"fails: outage"| P["pause, check again<br/>1 s to 30 s, no limit"] --> A
    H -->|"passes: only this event"| R["retry after 1, 2, 4 s;<br/>later events go on"] --> A
    H -->|"400, or 3 retries failed"| D[("search.events.dlq")] --> C
    K -->|"not valid JSON"| D
```

`CardEventsConsumer` is a plain Confluent.Kafka consumer with manual commit, without CAP. It handles one event at a time, and uses only the event and its own table.

- **Versions decide, not the order.** Events arrive in any order and more than once ([rules](../contracts/README.md)). The upsert ends with `WHERE card_embeddings.version < excluded.version`.
- **Unchanged text keeps its vector** (`text_hash`): a favorite, a move or an archive doesn't call the embedder.
- **A delete** empties the row and keeps its version, then prunes that user's rows deleted over 14 days ago. An old event can arrive about 8 days late (1 day of send retries + 7 days in Kafka). Raise the constant if Kafka's retention is raised.
- **Commit:** each partition up to its oldest unfinished event. After a restart the events from there are read again, and those already applied are skipped.
- **Kafka down, or the topic missing:** the consumer logs an error and starts again every 5 seconds.

`search.events.dlq` holds the original event with an `error` header, for 30 days. An event there needs a developer: fix the cause, then send it to `collections.events.v1` again.

| Metric (meter `SearchService.Events`) | Alert |
|---|---|
| `search.events.dead_lettered` | On any increase. An error is logged too. |
| `search.events.lag_seconds` | When it stays high: age of the oldest unfinished event, 0 when idle. An outage, or the consumer is behind. |

## Data model

Schema `search`, owned by the role `search_service`. That role can also read the `collections_read` views, but never `collections.*`.

```mermaid
erDiagram
    card_embeddings {
        text card_id PK "no foreign key to collections.cards"
        text user_id "indexed, query filter"
        bigint version "last applied event"
        vector embedding "vector(768), null after a delete"
        bytea text_hash "SHA-256 of the embedded text, null after a delete"
        timestamptz deleted_at
    }
```

There is no vector index: a search scans one user's rows.

## When a reindex is needed

When the embedding model changes, the vector table is lost, or a bug stored wrong vectors. **There is no way to do it yet**: Kafka keeps events for 7 days, so older cards can't be read from it again. The usual solution is an operation in CollectionsService that publishes every card again. Add it before there are real users. In development, reset the Postgres and Kafka volumes together.

nomic-embed-text reads at most 2,048 tokens, so only the start of a long card can be found.

## Run

Under Aspire it starts as `search-service` on port 5058, after `collections-service` and once both models are pulled. The gateway sends `/api/RAG/**` here. A direct call needs an `X-Profile: {"id":"…","name":"…"}` header.

| Setting | Meaning |
|---|---|
| `SearchDB:ConnectionString` | Postgres, as `search_service` |
| `ConnectionStrings:kafka` | Kafka bootstrap servers |
| `Embedding:Endpoint`, `Embedding:Model` | OpenAI-compatible embeddings endpoint |
| `Answer:MaxCardChars` | Each card's text in the prompt is cut there (default 3000), so three cards fit the 4096-token context |
| `Answer:Ollama:*` | The shared [`OllamaChatOptions`](../SaveApp.Llm/README.md). Context size and keep-alive are set on the Ollama server. On a shared one, use the same `Model` as SuggestService's `Suggest:Ollama` |

There is one squashed `InitialCreate`. On a schema change, delete `SearchService/src/Persistence/Migrations` and regenerate it from `CollectionsDB/` (where the `dotnet-ef` manifest is):

```bash
dotnet ef migrations add InitialCreate -o Persistence/Migrations --namespace SaveApp.Search.Persistence.Migrations --project ../SearchService/src --startup-project ../SearchService/src
```

EF writes the snapshot to `src/SaveApp/Search/Persistence/Migrations/`: move it to `src/Persistence/Migrations/`.

## Tests

```bash
dotnet test SearchService/tests/SearchService.Tests              # unit, no Docker
dotnet test SearchService/tests/SearchService.IntegrationTests   # Docker + postgres-vector:latest
```

The integration tests use Postgres with the AppHost's real init scripts, and events built by CollectionsService's own code. `KafkaTests` runs both services' real `Program.cs` around a real Kafka: an outage, and one bad card.
