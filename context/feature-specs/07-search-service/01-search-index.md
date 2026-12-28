# 01 – Search index fed from Kafka

## Goal
A new SearchService consumes `collections.events.v1` and keeps one row per card in its own schema: the card, its vector and its version. CollectionsService does not change and keeps serving search until 02, so this can be merged on its own.

## Implementation
1. **Project `SearchService/src/SearchService.csproj`** (namespace `SaveApp.Search`), built like AnalyticsService: `AddServiceDefaults()`, `/health`, launchSettings port 5058, references to `SaveApp.ServiceDefaults`, `SaveApp.Users` and `SaveApp.Contracts`. Packages: EF Core + Npgsql, Pgvector, and the CAP packages at CollectionsService's version (10.1.0). Add it and its tests to `Collections.slnx`.
2. **Postgres `SaveApp.AppHost/Postgres/init/30-search.sh`**: login role `search_service` and schema `search` owned by it. Not in `shared_reader`.
3. **Table `search.cards`** (EF, one squashed `InitialCreate`, applied at startup):

   | Column | Type | Notes |
   |---|---|---|
   | `user_id`, `card_id` | text | Primary key |
   | `version` | bigint | Last applied event version |
   | `card` | jsonb, null | The event's `CardResponse`. Null = deleted (tombstone) |
   | `embedding` | vector(768), null | Null only for a tombstone |
   | `deleted_at` | timestamptz, null | When the tombstone was stored; indexed for the purge |

   - A check constraint: a row has either `card` and `embedding`, or `deleted_at`.
   - A global query filter on `ICurrentUser.UserId`, as in `CollectionsDBContext`.
   - No vector index: search scans one user's rows, as today.
4. **Consumer.** A CAP subscriber on topic `collections.events.v1`, group `search`, starting from the earliest event (set `auto.offset.reset` explicitly).
   - It takes the message as JSON and reads `type` first. `CARD_*` types are handled. Every other type, unknown ones included, is acknowledged and skipped, so a new event type never fails here. `COLLECTION_DELETED` needs no work: each of its cards has its own `CARD_DELETED`.
   - It calls `IUserContext.Set(event.userId)` in the message's scope before touching the database.
   - CAP stores its tables in schema `search`. `search_service` can't create schemas, so it needs the same `OwnedSchemaStorageInitializer` change as CollectionsService.
5. **Applying an event** (the rules in `contracts/schemas/events.yaml`):
   - **Create, update, move:** skip if the stored `version` is the same or newer. Build the card's text. If it equals the stored card's text, reuse the stored vector (a move, reorder, favorite or archive never calls the embedder); otherwise embed it. Then write card, vector and version in **one** upsert.
   - **Delete:** upsert a tombstone (`card` and `embedding` null). It never calls the embedder, so deletes work while Ollama is down.
   - Every upsert is guarded in SQL: `ON CONFLICT (user_id, card_id) DO UPDATE … WHERE cards.version < excluded.version`. The guard, not the earlier read, is what makes duplicates and out-of-order events safe.
6. **Card text.** Copy `Card.ToText()` to a `CardText.For(CardResponse)` with its tests: `"{Key}: {Value}"`, only the key for IMAGE, and key · artist · album for AUDIO. 02 deletes the original.
7. **Embeddings.** Copy `EmbeddingService` (nomic prefixes, `Embedding:*` config) with its tests. 02 deletes the original.
8. **Failures.** The handler throws and CAP retries. The message waits in `search.received` and blocks no other card.
   - Use the outbox's policy: 1440 retries × 60 s ≈ 1 day, then `Failed` and kept for 90 days.
   - When a message is given up, log an error and add to a counter, `search.events.gave_up`.
   - `search.received` acts as the dead-letter store, so there is no separate dead-letter topic (06 had planned one). Requeue with one SQL statement, documented in the README.
9. **Tombstone purge.** A daily background job deletes tombstones older than 90 days for all users (`Search:TombstoneRetentionDays`). This is the minimum the contract allows.
10. **AppHost.** `search-service` with `SearchDB__ConnectionString` (as `search_service`, with a generated, persisted password parameter), `Embedding__*` and the Kafka reference. It waits for the database, Kafka, the embedding model and `collections-service` (which creates the topic).
11. **CI (`verify.yml`).** Add `SearchService/` to the `dotnet` path filter, the NuGet cache keys, and the unit and integration test steps.
12. **Docs.** `SearchService/README.md` with the data model and event flow, linked from the root README. Update CLAUDE.md, the AppHost README and `contracts/README.md`.

## Scope Limits
- No HTTP endpoint except `/health`. The chat still uses CollectionsService.
- Until 02 is merged, every new or changed card is embedded twice, once by each service.
- No rebuild or backfill (see STATUS).

## Dependencies
- None. Feature 06 is on `main`.

## Check When Done
- [ ] Unit tests: card text per type, and which event types are handled or skipped.
- [ ] Integration tests on a real Postgres with the real init scripts, logged in as `search_service`:
  - [ ] Create, update, move and delete give the expected row.
  - [ ] The same event twice changes nothing.
  - [ ] An older event after a newer one is ignored, and a late update after a delete does not bring the card back.
  - [ ] A move does not call the embedder.
  - [ ] With the embedder failing, the stored row is unchanged and a retry succeeds.
  - [ ] Two users with the same card id don't affect each other.
  - [ ] The purge removes only tombstones older than the limit.
  - [ ] `search_service` can't read `collections.*` or `collections_read.*`.
- [ ] One test with a real Kafka container and a message published by CollectionsService's CAP setup, so the two services agree on headers and JSON.
- [ ] `aspire run`: a card created in the app appears in `search.cards`, and the trace covers request → Kafka → embedding.
