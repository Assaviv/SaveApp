# 01 – CAP outbox: Kafka, CAP and publishing from the repository

## Goal
Every user change (a card or collection created, updated, moved or deleted) publishes one `CollectionsEvent` (02) to the Kafka topic `collections.events.v1`, keyed by `userId`. We use the **CAP** library (`DotNetCore.CAP`, MIT) as the transactional outbox. `PublishAsync` stores the message in CAP's `published` table inside the same Postgres transaction as the change. CAP sends it after the commit, retries it, and keeps the messages that keep failing. A crash loses no event, a Kafka outage never slows or fails a user write, and one message that fails blocks nobody.

The decision and its trade-offs are in [PROBLEMS.md](PROBLEMS.md). The CAP behavior below was measured in a spike (CAP 10.1.0, Kafka 4.1, Postgres) and checked in CAP's source.

## Implementation
1. **AppHost.**
   - `SaveApp.AppHost.csproj`: add `Aspire.Hosting.Kafka` (17.0.0, like the other Aspire packages).
   - `AppHost.cs`:
     - `var kafka = builder.AddKafka("kafka").WithKafkaUI().WithEnvironment("KAFKA_HEAP_OPTS", "-Xmx512m -Xms256m");` The dev laptop is low on RAM and also keeps two Ollama models loaded.
     - `.WithDataVolume()` always, not only with `isPersistent`: a restart must not lose events that were already sent.
     - On `collections-service`: `.WithReference(kafka).WaitFor(kafka)`. It receives `ConnectionStrings__kafka`.
2. **Packages** (`CollectionsDB/src/CollectionsService.csproj`), all the same CAP version (10.1.x):
   - `DotNetCore.CAP`, `DotNetCore.CAP.Kafka`, `DotNetCore.CAP.PostgreSql`
   - `DotNetCore.CAP.OpenTelemetry`: traces from the request to the Kafka message, with `traceparent` in the headers
   - No `Aspire.Confluent.Kafka`: CAP brings its own producer.
3. **Options**, section `Events` (`Services/Events/EventsOptions.cs` with a source-generated `[OptionsValidator]`, like `AnswerOptions`; defaults in `appsettings.json`):

   | Option | Default | Why |
   |---|---|---|
   | `Topic` | `collections.events.v1` | |
   | `Partitions` | 1 | Enough at this scale; can be raised later, never lowered |
   | `SendTimeoutSeconds` | 30 | librdkafka's `message.timeout.ms` (its default is 300 s). Tests use 1 |
   | `RetryIntervalSeconds` | 60 | CAP's `FailedRetryInterval` |
   | `RetryCount` | 1440 | About 1 day of retries at 60 s: the longest Kafka outage that heals itself (see "Retry policy") |
   | `FailedExpirySeconds` | 7776000 | 90 days. CAP's default is 15 days, after which a failed message is **deleted** |
4. **`Program.cs`:**
   ```csharp
   builder.Services.AddCap(x =>
   {
       x.UseEntityFramework<CollectionsDBContext>(o => o.Schema = "collections"); // collections_service can't create schemas
       x.UseKafka(k =>
       {
           k.Servers = builder.Configuration.GetConnectionString("kafka");
           k.MainConfig["acks"] = "all";
           k.MainConfig["enable.idempotence"] = "true";
           k.MainConfig["compression.type"] = "lz4";
           k.MainConfig["message.timeout.ms"] = (events.SendTimeoutSeconds * 1000).ToString();
       });
       x.EnablePublishParallelSend = true;   // REQUIRED: without it, every commit waits for Kafka (measured ~30 s each while Kafka was down)
       x.FailedRetryInterval = events.RetryIntervalSeconds;
       x.FailedRetryCount = events.RetryCount;
       x.FailedMessageExpiredAfter = events.FailedExpirySeconds;
       x.FailedThresholdCallback = f => /* log an error with the message id, name and last exception */;
   });
   ```
   - CAP creates its tables `collections.published` and `collections.received` at startup. The names are fixed by CAP; only the schema can be set.
   - **CAP's table script starts with `CREATE SCHEMA IF NOT EXISTS`, which `collections_service` may not run** (Postgres checks the database's CREATE privilege before `IF NOT EXISTS`; found in the integration tests, the spike ran as superuser). `OwnedSchemaStorageInitializer` subclasses CAP's `PostgreSqlStorageInitializer`, drops that statement and replaces CAP's `IStorageInitializer`; the init script already made the schema.
   - Leave `UseStorageLock` off: there is one instance, and the duplicates it prevents are harmless to consumers (02).
   - Register CAP's tracing with `.AddCapInstrumentation()` on the OpenTelemetry tracer provider.
   - **Topic:** a small hosted service creates `Events:Topic` with `Events:Partitions` partitions and replication factor 1, using the Confluent `AdminClient` (which comes with `DotNetCore.CAP.Kafka`), and grows an existing topic to that count (so raising the setting later needs only a restart). It retries in the background while Kafka is down and never blocks startup. Don't rely on broker auto-create, which makes 1 partition.
5. **`Services/Events/CollectionsEventFactory.cs`.** A pure static class, unit-tested. It builds the `CollectionsEvent` (generated type from 02):
   - For created, updated and moved events, from the saved domain `Card` / `Collection`. It reuses `CollectionMapper.ToResponse` / `ToMetadataResponse` (`Api/Mapping/CollectionMapper.cs`), so the event has exactly the API's shape.
   - For deletes, from the `Tombstone` row: a `DeletedResponse` with `kind` `CARD` / `COLLECTION` and the tombstone's version.
   - `eventId` = `Guid.NewGuid()`. `occurredAt` = the row's `UpdatedAt`, or the tombstone's `deleted_at`.
   - **Media is stripped, text never is** (a search service will be fed from these events):
     - IMAGE: a `data:` value becomes `null`. AUDIO: `src` / `cover` are removed when they are `data:` URLs. Then `valueOmitted = true`.
     - Every text field is sent whole. The API limits text to 150,000 characters per card (key + value, media not counted) or collection (400), at worst 900 KB of JSON, so an event fits Kafka's default 1 MB (unit-tested per character). The composer, card editing and the Android share check the limit first, since a refused change blocks the outbox.
     - `EventJson` uses the relaxed JSON encoder: Hebrew stays 2 bytes a letter instead of 6.
     - `rank` (an order key, not text) is cut to 1,000 chars, and the API refuses an id over 36 characters (400).
6. **`Services/Events/EventPublisher.cs`.** A small class injected into the repository, so the repository doesn't grow helpers.
   - `PublishAsync(CollectionsEvent e)` calls `ICapPublisher.PublishAsync(topic, e, headers)`, with `KafkaHeaders.KafkaKey` (`cap-kafka-key`) = `e.UserId`.
   - `BeginAsync()` returns `db.Database.BeginTransactionAsync(capPublisher, autoCommit: false)`. It must not be `async`: CAP keeps the transaction in an `AsyncLocal`, which an async wrapper loses, and events would then be stored outside the transaction.
7. **Publishing from every write in `EfCollectionsRepository`.** Each write method runs in one transaction: write, build the event(s), publish, commit. When nothing was written (an idempotent replay, a missing row), it publishes nothing. `userId` is `ICurrentUser.UserId`.

   | Method | Change | Event(s) |
   |---|---|---|
   | `CreateCollectionAsync`, `TryCreateInboxAsync` | After `SaveChanges` (EF reads back `version` / `updated_at`) | `COLLECTION_CREATED` |
   | `UpdateCollectionAsync` | Keep `ExecuteUpdate`. If 1 row changed, re-read the row (`AsNoTracking`) in the same transaction for its new version | `COLLECTION_UPDATED` |
   | `RemoveCollectionAsync` | In the transaction: `ExecuteDelete` the collection (the FK cascade deletes the cards), then read the new tombstones of the collection and of its cards (by `collection_id`, so a card added by a concurrent request is included) | One `CARD_DELETED` per card + `COLLECTION_DELETED`, published in tombstone-version order |
   | `CreateCardAsync` | After `SaveChanges` | `CARD_CREATED` |
   | `UpdateCardAsync` | Only if EF actually updated the row. `SetValues` also copies the never-saved `CreatedAt` / `Version` / `UpdatedAt`, so those are reset first, and `Card.Value` (`JsonElement`) gets a by-content `ValueComparer` (EF compared it by reference, so an identical PUT bumped the version). The event is built from the row re-read after the save, since a concurrent move may have changed other columns | `CARD_UPDATED` |
   | `MoveCardAsync` | Only if `CollectionId` or `Rank` changed (EF sends no UPDATE otherwise). Row re-read after the save, as above | `CARD_MOVED` |
   | `DeleteCardAsync` | Keep `ExecuteDelete`. If 1 row was deleted, read its tombstone | `CARD_DELETED` |

   Embeddings emit nothing. `TombstonePurgeService` emits nothing.
8. **Observability** (`Services/Events/EventMetrics.cs`, meter `CollectionsService.Events`, registered with `AddMeter`; shown in the Aspire dashboard's Metrics tab). CAP has no failure metrics of its own (its EventCounter source only counts throughput), so:
   - **Counters from CAP's `DiagnosticListener`** (`CapDiagnosticListener`, one event per send attempt): `collections.events.sent`, `collections.events.send_errors` (tag `error` = the Kafka error code such as `Local_MsgTimedOut` / `MsgSizeTooLarge`, else the exception type), `collections.events.send_duration` (ms histogram).
   - `collections.events.gave_up`: counter from `FailedThresholdCallback`, which also logs an error with the requeue SQL. Each event counts once: CAP's overlapping retry passes can call it several times.
   - **Gauges read from `collections.published` every 10 s:** `collections.events.pending` (`Scheduled`, or `Failed` with `Retries < RetryCount`), `collections.events.failed` (`Failed` with `Retries >= RetryCount`: gave up, needs a requeue) and `collections.events.oldest_pending_age` (s, how far consumers lag). CAP marks a row `Failed` after **every** failed attempt (measured), so `StatusName = 'Failed'` alone would count events that are still retrying.

### Retry policy (why 1 day, and what is never retried)
CAP retries **every** failed send the same way. Its source has no "don't retry" path: `KafkaOptions.RetriableErrorCodes` only applies to consuming. So:
- **Failures that retrying can't fix are prevented before publishing.** Media is stripped and the text limit keeps every event under 1 MB (step 5), and the event is our generated contract type, so it always serializes. If a bug still lets one through, it blocks no one. It retries quietly for a day, then turns `Failed`, logs an error and shows on the gauge.
- **Failures that retrying does fix** are Kafka down, timeouts and leader changes. They are the only ones left, and the retry window is sized for them: `RetryCount` 1440 × 60 s ≈ 1 day of outage heals itself.
- **After the window**, messages stay `Failed` (kept 90 days) and are sent again by a requeue: `UPDATE collections.published SET "Retries" = 0 WHERE "StatusName" = 'Failed';`. CAP's retry processor picks up `Failed` and `Scheduled` rows with `Retries < FailedRetryCount` that are older than `FallbackWindowLookbackSeconds`.

### Crash cases
| Crash point | Result |
|---|---|
| Before the transaction commits | Neither the change nor the message exists |
| After the commit, before CAP sends | The message is `Scheduled` in `collections.published`, and the retry processor sends it after the restart |
| After Kafka acknowledged it, before CAP marks it `Succeeded` | Sent again: a duplicate, which consumers ignore (02) |
| Kafka down | Writes stay fast (parallel send). Messages retry for up to a day, then stay `Failed` for a requeue |

## Scope Limits
- No consumer, and no CAP subscriber (`received` stays empty).
- No ordering guarantee. CAP sends in parallel and retries later; consumers follow 02's rules.
- No CAP dashboard (`DotNetCore.CAP.Dashboard`). It could come later for browsing and requeuing.
- No `UseStorageLock` (one instance; duplicates are harmless).
- No change to the version/tombstone triggers: they still power sync, and the delete events read their versions.

## Dependencies
- 02 (the generated `CollectionsEvent` / `CollectionsEventType`).

## Check When Done
- [ ] `dotnet build Collections.slnx` passes (✅ build and all tests; `aspire run` not checked yet), and `aspire run` shows `kafka` and `kafka-ui` healthy, with collections-service waiting for Kafka.
- [x] **Unit tests** (`CollectionsService.Tests`) for `CollectionsEventFactory`: every type, `data:` stripping, long text kept whole, `valueOmitted`, and delete events from tombstones.
- [x] **Integration tests** (`CollectionsService.IntegrationTests`). Point CAP at an unreachable broker with a short timeout: the messages stay in `collections.published`, which is exactly what the tests check (`"Name"` = the topic, `"Content"` holds the event).
  - Each of the 8 write methods stores the right event(s), with versions equal to the row's or tombstone's.
  - An idempotent replay (create twice, a move to the same rank, an update with no change) stores nothing new.
  - A failed write (a card in a missing collection) stores nothing.
  - A collection delete stores N × `CARD_DELETED` + `COLLECTION_DELETED`.
  - No stored content contains `data:`.
  - Two users' events carry their own `userId`.
- [ ] **Happy path** in the web app: create a collection, add 3 cards (an uploaded image and audio file among them), edit one, reorder one, move one, delete the collection. Kafka UI shows every event with key = user id, no `data:`, and `valueOmitted: true` on the media cards.
- [ ] **Kafka outage:** stop `kafka` in the Aspire dashboard and make 5 changes. The app stays fast, and the 5 rows are `Scheduled`/`Failed` with retries growing. Start Kafka: all 5 arrive within a few minutes.
- [ ] **Crash:** `kill -9` the service right after a few changes, restart it, and every confirmed change reaches the topic.
- [ ] **Tracing:** in the Aspire dashboard, a card create shows the CAP publish span in the same trace.
- [x] `CLAUDE.md`:
  - Kafka in the AppHost list.
  - An events bullet under the backend structure: CAP, the topic and key, "every repository write publishes its event in the same transaction", parallel send, the retry policy, `Events:*` config.
  - Outbox → Kafka in the request flow diagram.
- [x] `CollectionsDB/README.md`: an "Events" section with a Mermaid flow (write + publish in one tx → `collections.published` → CAP → Kafka) and the crash table.
- [x] `SaveApp.AppHost/README.md`: the `kafka` and `kafka-ui` resources.
- [ ] `CollectionsArchitecture/` diagram: add Kafka.
