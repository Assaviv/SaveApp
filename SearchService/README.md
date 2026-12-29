# SearchService

Keeps one vector per card, for search. CollectionsService's Kafka events tell it what to embed. It stores **no copy of the card**, and never calls CollectionsService.

It has no API yet, only `/health`. The chat still searches in CollectionsService until sub-feature 02 of [07-search-service](../context/feature-specs/07-search-service/STATUS.md) moves search and answers here. Until then, both services embed every new or changed card.

## Event flow

```mermaid
flowchart LR
    CS["CollectionsService<br/>(CAP outbox)"] --> K[("Kafka<br/>collections.events.v1")]
    K -->|"group search.v1"| CAP["CAP consumer"]
    CAP -->|"1. store message"| R[("search.received")]
    CAP -->|"2. handle"| H["CardEventsSubscriber<br/>sets the event's user"]
    H --> I["CardEmbedder"]
    I -->|"only if the text changed"| E["EmbeddingService"] --> OL["Ollama<br/>nomic-embed-text"]
    I -->|"one guarded upsert"| C[("search.card_embeddings")]
    CS -->|"card deleted: foreign key cascade"| C
    R -.->|"failed: retry every 60 s, ~1 day"| H
```

| Event | What happens |
|---|---|
| `CARD_CREATED`, `CARD_UPDATED`, `CARD_MOVED` | Skipped if the stored version is the same or newer. If the hash of the card's text (`CardText`) is unchanged, the stored vector is reused; otherwise the text is embedded. Vector, hash and version are written in one upsert. |
| `CARD_DELETED` | Skipped: the foreign key already deleted the vector, in the same transaction as the card. |
| Anything else, unknown types included | Acknowledged and skipped. |

Events can arrive twice and in any order ([consumer rules](../contracts/README.md#events)). Every upsert therefore ends with `WHERE card_embeddings.version < excluded.version`. That guard decides, not the earlier read, which another event can overtake. An event for a card that was deleted meanwhile fails the foreign key and is ignored, so a late event can't bring a card back.

## Data model

Schema `search`, owned by the role `search_service`, which can read no other schema. It may only reference `collections.cards`.

```mermaid
erDiagram
    collections_cards ||--o| card_embeddings : "ON DELETE CASCADE"
    card_embeddings {
        text card_id PK, FK "collections.cards"
        text user_id "indexed"
        bigint version "last applied event version"
        vector embedding "vector(768)"
        bytea text_hash "SHA-256 of the embedded text"
    }
```

- A query filter on `ICurrentUser.UserId` scopes every EF query. The consumer calls `IUserContext.Set(userId)` first, in the message's own DI scope.
- There is no vector index: a search scans one user's rows.
- `received`, `published` (unused) and `lock` in the same schema are CAP's.
- The foreign key needs `collections.cards`, so CollectionsService must have started once before this service's first start.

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
- Reset the Postgres and Kafka volumes together. A new Kafka next to an old database has no events for the existing cards.
- nomic-embed-text reads at most 2,048 tokens, so only the start of a long card can be found.

## Run

Under Aspire it starts as `search-service` on port 5058, after `collections-service`.

| Setting | Meaning |
|---|---|
| `SearchDB:ConnectionString` | Postgres, as `search_service` |
| `ConnectionStrings:kafka` | Kafka bootstrap servers |
| `Embedding:Endpoint`, `Embedding:Model` | OpenAI-compatible embeddings endpoint |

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

- **Unit:** card text per type, which event types are handled or skipped, the embedding request.
- **Integration:** Postgres with the AppHost's real init scripts, as `search_service`. `CardEmbedderTests` applies events built by CollectionsService's own `CollectionsEventFactory` and `EventJson`, and deletes cards and collections as CollectionsService does. `KafkaTests` runs both services' real `Program.cs` around a real Kafka: events published before the first start, embedder timeouts, retries, an unknown type and broken messages.
