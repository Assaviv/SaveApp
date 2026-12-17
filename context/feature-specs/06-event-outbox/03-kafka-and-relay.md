# 03 – Kafka and the outbox relay

## Goal
Kafka runs under Aspire. A background relay in CollectionsService publishes every `collections.outbox` row (01) as a `CollectionsEvent` (02) to the topic `collections.events.v1`, in per-user order, and deletes a row only after Kafka acknowledged it. A crash, a restart or a Kafka outage loses no event; at worst an event is sent twice.

In this sub-feature, a row that fails for good (a bug) still blocks the relay with a backoff. 04 replaces that with the dead-letter table, so no user is blocked. 03 must put the failure handling in one place (step 4.5) so 04 changes only that.

## Implementation
1. **AppHost.**
   - `SaveApp.AppHost.csproj`: add `Aspire.Hosting.Kafka` (17.0.0, like the other Aspire packages).
   - `SaveApp.AppHost/AppHost.cs`:
     - `var kafka = builder.AddKafka("kafka").WithKafkaUI().WithEnvironment("KAFKA_HEAP_OPTS", "-Xmx512m -Xms256m");` The heap cap matters: the dev host is a low-RAM laptop that also keeps two Ollama models loaded.
     - In the `isPersistent` block: `kafka.WithDataVolume();`.
     - On `collections-service`: `.WithReference(kafka).WaitFor(kafka)`. It receives `ConnectionStrings__kafka`.
2. **Service packages and options.**
   - `CollectionsDB/src/CollectionsService.csproj`: add `Aspire.Confluent.Kafka`. It brings `Confluent.Kafka`, the producer health check and OTel metrics.
   - `CollectionsDB/src/Services/Events/OutboxOptions.cs`, section `Outbox`: `Topic` (default `collections.events.v1`), `Partitions` (3), `BatchSize` (100), `PollInterval` (1 s), `MaxBackoff` (30 s), `MessageTimeout` (30 s). Add a source-generated `[OptionsValidator]` `OutboxOptionsValidator`, like `AnswerOptions` / `AnswerOptionsValidator` (`Services/Llm/AnswerOptions.cs`). Put the defaults in `CollectionsDB/src/appsettings.json`.
   - `Program.cs`:
     - `builder.AddKafkaProducer<string, byte[]>("kafka", s => { s.Config.Acks = Acks.All; s.Config.EnableIdempotence = true; s.Config.MaxInFlight = 5; s.Config.CompressionType = CompressionType.Lz4; s.Config.LingerMs = 5; s.Config.MessageTimeoutMs = <Outbox:MessageTimeout>; });` librdkafka's default message timeout is 300 s, far too long to wait on a dead broker.
     - The options binding plus `ValidateOnStart`.
     - `builder.Services.AddHostedService<OutboxRelayService>();`
3. **`CollectionsDB/src/Services/Events/OutboxEventMapper.cs`.** Turns one outbox row into a `CollectionsEvent`. A pure function, unit-tested in `CollectionsService.Tests`.
   - The `payload` is already in the contract shape (01). Deserialize it into the generated `CardResponse`, `CollectionMetadataResponse` or `DeletedResponse` (by `type`; camelCase, `JsonStringEnumConverter`) and set it on `card` / `collection` / `deleted`. No domain detour.
   - `eventId`, `type`, `version`, `userId`, `occurredAt` and `valueOmitted` (only when true) come from the outbox columns.
   - An unknown `type` or a payload that doesn't deserialize throws `OutboxMappingException` (with the row id).
4. **`CollectionsDB/src/Services/Events/OutboxRelayService.cs`** (`BackgroundService`):
   - **One leader.** Open a dedicated `NpgsqlConnection` (connection string from `CollectionsDBSettings`) and loop `SELECT pg_try_advisory_lock(hashtext('collections:outbox_relay'))` every 5 s until it returns true. It is a **session** lock: if the process dies or the connection drops, Postgres releases it and another instance takes over. If the connection breaks, dispose it and go back to this step.
   - **Topic.** Before the first batch, create `Outbox:Topic` with the Confluent `AdminClient` (bootstrap servers = `GetConnectionString("kafka")`), with `Outbox:Partitions` partitions and replication factor 1. Ignore `TopicAlreadyExists`.
   - **Batch loop**, on the leader connection. **No transaction and no `FOR UPDATE`:** the advisory lock already makes this the only relay, and a transaction held open while Kafka is slow would hold back vacuum for the whole database.
     1. `SELECT id, event_id, user_id, type, entity_id, version, payload, value_omitted, created_at FROM collections.outbox ORDER BY id LIMIT @batch` (command timeout 30 s).
     2. Map the rows in id order (step 3). Stop at the first row that throws; only the rows before it are produced.
     3. `Produce` each mapped row, in id order: key = `user_id`; value = the JSON-serialized `CollectionsEvent` (camelCase, `JsonStringEnumConverter`) as UTF-8 bytes; headers `event-id` and `event-type`. Then `Flush(MessageTimeout + 5 s)` and read every delivery report.
     4. **Delete the acknowledged prefix:** the rows in id order up to (not including) the first row that was not acknowledged. `DELETE FROM collections.outbox WHERE id = ANY(@ids)` (one autocommit statement). Rows after the first failure are retried even if Kafka acked them: a few duplicates, which consumers ignore (02), in exchange for keeping each user's order.
     5. **The first failed row** (a mapping exception, or a delivery error), handled in one method `HandleFailureAsync(row, error)`. In 03: log it as an error with the row id, type and user, wait the backoff (1 s, doubling up to `Outbox:MaxBackoff`), and retry from that row. 04 replaces this method's body.
     6. After a batch with no failure, reset the backoff. A full batch loops at once; otherwise wait `Outbox:PollInterval`.
   - **Can't hang.** Every call has a timeout (Npgsql command timeout, `Flush` timeout, `MessageTimeout`), so an iteration always ends. The service records the time of its last finished iteration, and a health check `outbox-relay` (registered with `AddCheck`, shown in the Aspire dashboard) reports Unhealthy when this instance is the leader and no iteration finished in 2 minutes.
   - **Observability.** On a `Meter("CollectionsService.Outbox")`, add two `ObservableGauge`s, read with a cheap query at most every 10 s: `collections.outbox.pending` (row count) and `collections.outbox.oldest_age_seconds` (`now() - min(created_at)`). Register the meter with `AddMeter` in `Program.cs` (or in `AddServiceDefaults`' metrics), so the Aspire dashboard shows it.
   - Kafka down or missing (for example plain `dotnet run` without Aspire) only makes the relay back off. **The API never waits for Kafka.**

### Crash cases (why no event is lost)
| Crash point | Result |
|---|---|
| Before the user's transaction commits | Neither the change nor its outbox row exists |
| After the commit, before the relay reads it | The row waits in `collections.outbox` and is sent after the restart |
| After Kafka acknowledged it, before the `DELETE` | The row is sent again: a duplicate, which consumers ignore (`version` ≤ the entity's last, 02) |
| Kafka unavailable | Rows pile up and the relay backs off, with no loss. The pending gauge shows the backlog |
| The relay's instance dies | Its advisory lock is released, and another instance (or the restarted one) continues from the oldest row |

Order holds: there is one relay, rows go in `id` order, a failure stops at the failed row (step 4.4), the producer is idempotent (with `MaxInFlight ≤ 5` it keeps per-partition order even across its own retries), the key is `userId`, and for one user `id` order = `version` order (01).

## Scope Limits
- No consumer. Moving RAG / embeddings out is a later feature.
- No dead-letter table: a row that fails for good blocks the relay until 04 ships.
- No `LISTEN/NOTIFY` wake-up. Polling every second is enough for now.
- One relay, no sharding (see STATUS: planned for).
- No `traceparent` propagation from the request to the event.
- No delivery guarantee beyond at-least-once (no Kafka transactions / exactly-once). Dedupe is the consumer's job, and the contract says so (02).

## Dependencies
- 01 (the `collections.outbox` table and the rows).
- 02 (the generated `CollectionsEvent` / `CollectionsEventType`).

## Check When Done
- [ ] `dotnet build Collections.slnx` passes, and `aspire run` shows `kafka` and `kafka-ui` healthy, with collections-service waiting for Kafka.
- [ ] Unit tests for `OutboxEventMapper`: each type maps to the right field, `valueOmitted` is copied, a bad payload throws `OutboxMappingException`.
- [ ] **Happy path.** In the web app: create a collection, add 3 cards (including an uploaded image and an uploaded audio file), edit one, reorder one, move one to another collection, then delete the collection. Kafka UI → `collections.events.v1` shows, in order: `COLLECTION_CREATED`, 3×`CARD_CREATED`, `CARD_UPDATED`, 2×`CARD_MOVED`, `CARD_DELETED` for the cards left, `COLLECTION_DELETED`. Check that:
  - every message is keyed by the user id;
  - `version` increases;
  - no message contains `data:`, and the media cards have `valueOmitted: true`;
  - `collections.outbox` is empty afterwards.
- [ ] **Kafka outage.** Stop `kafka` from the Aspire dashboard and make 5 changes: the app still works, `SELECT count(*) FROM collections.outbox` = 5, and the pending gauge shows 5. No transaction stays open: `pg_stat_activity` shows no `idle in transaction` session for the relay. Start Kafka: the 5 events arrive in order and the table empties.
- [ ] **Crash.** `kill -9` the collections-service process while you make changes, then restart it. Every change the API confirmed is on the topic: compare the topic's versions with `GET api/Sync/changes?since=0` and a later delta.
- [ ] **Single leader.** Run a second collections-service instance: only one logs that it holds the relay lock. Kill that one, and the other takes over within about 5 s.
- [ ] `CLAUDE.md`:
  - Kafka in the AppHost list.
  - An outbox / relay bullet under the backend structure: topic, key, guarantees, the acknowledged-prefix delete, `Outbox:*` config.
  - The request flow diagram shows outbox → Kafka.
- [ ] `CollectionsDB/README.md`: an "Events" section with a Mermaid flow (write tx → `collections.outbox` → relay → Kafka) and the crash table.
- [ ] `SaveApp.AppHost/README.md`: the `kafka` and `kafka-ui` resources.
- [ ] `CollectionsArchitecture/` diagram: add Kafka.
