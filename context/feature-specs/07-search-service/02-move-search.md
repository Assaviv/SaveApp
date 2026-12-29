# 02 – Move search and embeddings to SearchService

## Goal
Embeddings, vector search and the chat answer leave CollectionsService. CollectionsService saves the client's change and publishes the event, as today. SearchService processes the events on its own and catches up later. The chat's endpoint, request and SSE events stay the same.

**This is a move.** One PR moves the files with `git mv` and edits them in place, so the review shows renames. New code is limited to the Kafka consumer, the vector table and the project setup. The PR starts from a new branch off `feat/search-service`.

## What moves

| From `CollectionsDB/src` | To `SearchService/src` |
|---|---|
| `Services/Embeddings/EmbeddingService.cs` | `Embeddings/` |
| `Domain/Cards/CardEmbedding.cs` | `Embeddings/` |
| `Card.ToText()` | `Embeddings/CardText.cs` |
| `Api/Controllers/RAGController.cs` | `Rag/` |
| `Application/Rag/IRagService.cs`, `RagService.cs` | `Rag/` |
| `Services/Llm/OllamaCardAnswerService.cs`, `AnswerOptions.cs`, `LlmWarmupService.cs` | `Rag/` |

- Their tests move with them.
- `OllamaChatOptions`, `OllamaTimings` and `TextLimits` move to a small shared project, `SaveApp.Llm/`, because Suggest stays in CollectionsService and uses them too.
- CollectionsService loses everything about embeddings: `card_embeddings`, `Card.Embedding`, `SearchCardsAsync`, `UpsertEmbedding`, `TryGetEmbeddingAsync`, the `Embedding` config and the Pgvector package. Regenerate its `InitialCreate`. Keep `CardSearchResult` (kept for future use).

## What is new

### 1. Vector table
`search.card_embeddings`, one row per card. EF, one squashed `InitialCreate`.

| Column | Type | Notes |
|---|---|---|
| `card_id` | text | Primary key |
| `user_id` | text | Indexed. A global query filter scopes every read to the user |
| `version` | bigint | Version of the last applied event |
| `embedding` | vector(768), null | Null after a delete |
| `text_hash` | bytea, null | SHA-256 of the embedded text. Null after a delete |
| `deleted_at` | timestamptz, null | When the delete was applied |

It holds no card text and has no foreign key to `collections.cards`: a delete in CollectionsService never touches this table.

### 2. Kafka consumer
One `BackgroundService` using `Confluent.Kafka`. **No CAP in SearchService**, so there are no message tables.

- Topic `collections.events.v1`, group `search`, `auto.offset.reset = earliest`.
- **Manual commit** (`EnableAutoCommit = false`): commit an event only after its result is saved, or after it is safely in the dead-letter topic. Never commit past an event that is still waiting for a retry.
- **An outage stops the consumer. A single bad event doesn't.**

When applying an event fails, first find out which of the two it is: embed a short fixed text and run `SELECT 1`.

| What happens | What the consumer does |
|---|---|
| Applied, or ignored as old | Commit |
| Collection event or unknown type | Commit |
| Not valid JSON | Send it to `search.events.dlq`, commit, go on |
| It fails, and **the check fails too**: Ollama or Postgres is down | **Stop consuming.** Don't commit; seek back to the event and continue when the check passes |
| It fails, but the check passes, and Ollama rejected the text (400) | Send it to `search.events.dlq`, commit, go on |
| It fails, but the check passes (e.g. only this card times out) | Put it on the in-memory retry list, go on with the next event |
| The dead-letter topic can't be written | Don't commit. Seek back and try again |

- The check decides, not the error code. A model that isn't pulled answers 404, for example, and that is an outage, not a bad card.
- **While stopped:** pause the partitions but keep polling, or Kafka drops the consumer after 5 minutes. Repeat the check with exponential backoff and jitter, from 1 second up to 30 seconds, with no limit. An outage doesn't use up a card's retries.
- Afterwards the events are handled one at a time, so there is no burst.
- Deletes wait too. Users don't notice: search reads the cards from the view, and a deleted card isn't there.

**Retries, in memory.** A failed card doesn't hold up the others: the version rule makes any order safe.
- Try it again after 1, 2 and 4 seconds (exponential backoff), each multiplied by a random factor between 0.5 and 1.5 (jitter). The loop runs a due retry between other events.
- After 3 failed retries, send it to the dead-letter topic.
- **Commit up to the oldest unfinished event of each partition.** After a crash or restart the consumer reads again from there. Events that were already applied are skipped by their version, without calling the embedder.
- The embedding timeout is 30 seconds, so one try holds up the next card for at most that long. The longest text measured took about 5 seconds. Embedding in parallel wouldn't help: Ollama runs one request at a time (`OLLAMA_NUM_PARALLEL=1`).
- The card keeps its old vector meanwhile: it is found by its old text and shown with its current text.

**Dead-letter topic** `search.events.dlq`: the original event, plus the error in a header, kept 30 days. An event here needs a developer. After the fix, send it to `collections.events.v1` again; the version check makes that safe.

**Metrics** (meter `SearchService.Events`):
- `search.events.dead_lettered` (counter): alert on any increase. It also logs an error.
- `search.events.lag_seconds` (gauge): the age of the oldest unfinished event, 0 when idle. Alert when it stays high: an outage, or the consumer is behind.

### 3. Applying an event
**One rule: apply an event only if its version is higher than the stored one.** The consumer uses only the event and its own table. It never reads the cards.

- **Create, update, move:** if the text's hash equals the stored one, keep the vector and store the new version. Otherwise embed the event's text. Save vector, hash and version together.
- **Delete:** keep the row, clear `embedding` and `text_hash`, store the delete's version and set `deleted_at`. This happens even if the card was never seen.
- The rule is enforced in the SQL (`ON CONFLICT (card_id) DO UPDATE … WHERE card_embeddings.version < excluded.version`), not by an earlier read.

| Order of arrival | Result |
|---|---|
| Delete (v3), then update (v2) or create (v1) | Ignored |
| Update (v2), then create (v1) | Ignored |
| The same event twice | Ignored |

### 4. Pruning deleted rows
After applying a delete, remove that user's old deleted rows. There is no background job.

```sql
DELETE FROM search.card_embeddings
WHERE user_id = @user AND deleted_at < now() - interval '14 days'
```

- **Why 14 days:** an old event can arrive about 8 days late: 1 day of send retries plus 7 days in Kafka (its default retention). Raise the constant if Kafka's retention is raised.
- **Accepted:** if someone resends a failed event by hand after that, for a card deleted since, an unused vector stays. Search doesn't show it.
- **No full reload is needed after pruning**, unlike the app's sync. There the tombstone is how the app learns about a delete. Here the delete is already applied, and the row only blocks late events.

### 5. Search
1. Read the user first (none: 401), then embed the question.
2. Take the user's nearest 3 vectors with cosine distance ≤ 0.5, skipping deleted rows.
3. Read those cards by id from the view `collections_read.cards_v1`, and keep the order. A card that is gone is left out.

- This is the **only** place SearchService reads card data. It needs the text for the answer and the source chips, and keeps no copy.
- Use two queries, not a join. A join would make Postgres read all of the user's cards from the view, uploaded media included.
- The view gets one new last column, `value_without_media`: the value without `data:` URLs, by the same rule as the events. Its `value` is null for every IMAGE and AUDIO, which would lose image links and an audio card's artist and album.

### 6. Setup
- **Shared library:** `SaveApp.Llm/`, a class library that both services reference, like `SaveApp.Users`. Each service keeps its own configuration.
- **Project:** `SearchService/` with `src/` and `tests/`, .NET 10, namespace `SaveApp.Search`, port 5058, built like AnalyticsService.
- **Postgres:** `30-search.sh` creates the role `search_service` (in `shared_reader`, to read the view) and its schema `search`.
- **AppHost:** `search-service` gets its connection string, `Embedding__*`, `Answer__Ollama__*` and Kafka. It is unproxied, so closing the chat stops Ollama. It waits for the database, Kafka, both models and `collections-service`, which creates the topic and the view. `AddServiceLogin` replaces the repeated password code for all three services.
- **Gateway:** route `/api/RAG/**` → `SEARCH_SERVICE_URL`, with a routing test.
- **CI:** add `SearchService/` and `SaveApp.Llm/` to the .NET jobs.
- **Contract:** no shape changes. The consumer rules in `events.yaml` and `contracts/README.md` say to keep tombstones for 90 days. Change that to "longer than Kafka's retention plus the send retries".
- **Docs:** CLAUDE.md and the READMEs. The SearchService README explains when a reindex is needed (see [STATUS](STATUS.md#known-limits)).

## What changes in behavior

| | Before | After |
|---|---|---|
| When a card is embedded | While it is being saved | After it is saved, from its event |
| Ollama is down | Card saved, not found until edited | Embedded once Ollama is back |
| Favorite or archive | Embedded again | Vector kept |
| Uploaded media in the chat's `cards` event | Image included | Left out; the thumbnail comes from the local store (03) |

Ranking, the distance limit, the prompt and the number of sources stay the same.

## Scope Limits
- No rebuild or backfill, and no tool to replay the dead-letter topic.
- No alerting system: the metrics show in the Aspire dashboard, which can't send alerts.
- No length limit on the question (maintenance note 07 stays open).
- No priority for the chat over embedding. Cards are embedded one at a time, so a question waits for a card or two.
- Suggest stays in CollectionsService. AnalyticsService keeps reading the views.

## Dependencies
- 03, or uploaded images lose their thumbnail in the chat.
- Dev databases must be reset for the new `InitialCreate`. With `IsPersistent` on, reset the Postgres and Kafka volumes together.

## Check When Done
- [ ] The PR shows the moved files as renames, and nothing about embeddings, RAG or Pgvector is left in `CollectionsDB/`.
- [x] SearchService has no CAP package and no CAP tables.
- [x] The moved tests pass.
- [x] New automated tests, for the key rules only:
  - [x] **Versions:** create, update, move and delete give the expected row, and every row of the order table is ignored, also when the older event is still embedding while the newer one is saved.
  - [x] **Unchanged text** doesn't call the embedder.
  - [x] **Pruning** removes that user's deleted rows older than 14 days, and only those.
  - [x] **Outage** (real broker, events published by CollectionsService): with the embedder down, nothing is committed and nothing is dead-lettered. When it is back, every event is applied.
  - [x] **One bad card** (same setup): the next event is applied before the failed card's retry, and the offset isn't committed past the failed one until it is finished. A card that keeps failing, and broken JSON, go to the dead-letter topic.
  - [x] **Backoff:** the delay doubles and stays within the jitter range.
  - [x] **Tenancy:** a search never returns another user's card, and `search_service` can't read `collections.*`.
  - [x] **View:** image links, artist and album are kept; uploaded media is not returned.
- [ ] CollectionsService saves a card with Ollama stopped, with no delay.
- [x] `scripts/check-breaking.sh feat/search-service` passes.
- [ ] `aspire run`, on web and mobile:
  - [ ] A new card is found shortly after it is saved, then its edited text, and after a delete it is not found.
  - [ ] Closing the chat mid-answer stops Ollama.
  - [ ] Search works with `collections-service` stopped.
