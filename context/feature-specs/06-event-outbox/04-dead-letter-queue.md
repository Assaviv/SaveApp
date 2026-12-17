# 04 – Dead-letter table (no row blocks anyone)

## Goal
A row that can never be published (a mapping bug, a message Kafka refuses) is **parked** in `collections.outbox_dead`, and the relay goes on with the next row at once. **No bug in one row blocks any user**, not even the row's own user. Parked rows are replayed after a fix is deployed, and they are sent as the entity's **current** state, so a replay never sends stale data. Consumers stay correct because they apply events by per-entity version (02).

Kafka itself being down is **not** a row problem: the relay still backs off for everyone and loses nothing (03). Parking rows during an outage would just flood the table.

## Implementation
1. **Table and replay function, in `CollectionsDB/src/Persistence/Sql/outbox.sql`** (idempotent, like the rest of the file):
   ```sql
   CREATE TABLE IF NOT EXISTS collections.outbox_dead (
       outbox_id     bigint      PRIMARY KEY,   -- the row's id in collections.outbox
       event_id      uuid        NOT NULL,
       user_id       text        NOT NULL,
       type          text        NOT NULL,
       entity_id     text        NOT NULL,
       version       bigint      NOT NULL,
       payload       jsonb       NOT NULL,
       value_omitted boolean     NOT NULL,
       created_at    timestamptz NOT NULL,
       error         text        NOT NULL,     -- exception or Kafka error code + reason
       attempts      int         NOT NULL,
       parked_at     timestamptz NOT NULL DEFAULT now()
   );
   ```
   `collections.replay_dead_outbox() RETURNS integer` (plpgsql, returns the number of dead rows handled). For each dead row in `outbox_id` order:
   - Lock the user's counter first (`SELECT 1 FROM collections.user_versions WHERE user_id = d.user_id FOR UPDATE`), so a replayed row keeps id order = version order with the user's live writes.
   - `*_DELETED`: insert it into `collections.outbox` again as it was (same `event_id`, `version` and payload). A delete is final, so its old state is its current state.
   - `CARD_*`: read the card now (`"Id" = d.entity_id AND "UserId" = d.user_id`). If it exists, `write_outbox(d.user_id, d.type, c."Id", c.version, collections.card_payload(c), collections.card_value_omitted(c))`. If it doesn't, write nothing: it was deleted since, and its `CARD_DELETED` is on the topic or in this table.
   - `COLLECTION_*`: the same with `collections.collection_payload(c)`.
   - Delete the dead row.

   The replayed event carries the current `version`. If newer events of that entity were already sent, it has the same version as the latest one and consumers ignore it (02). If not, it brings them up to date. A row that fails again is parked again with fresh attempts.
2. **Failure policy, `CollectionsDB/src/Services/Events/OutboxFailurePolicy.cs`.** A pure class, unit-tested:
   - **Permanent, park at once:**
     - `OutboxMappingException` (03) or a serialization exception.
     - A delivery error for the message itself: the Confluent `ErrorCode`s for a message too large or an invalid record (`MsgSizeTooLarge`, `Local_MsgSizeTooLarge`, `InvalidMsg`, `InvalidRecord`, `Local_BadMsg`; check the exact names in the installed `Confluent.Kafka`).
   - **Anything else is transient** (broker down, timeout, leader change): back off and retry, as in 03.
   - **Poison guard for unknown errors.** Keep an in-memory attempts count per row id. When the same row has failed `Outbox:MaxAttempts` times (default 5) **and Kafka is reachable** (`AdminClient.GetMetadata(topic, 5 s)` succeeds), park it with `error` = the last error. When Kafka is not reachable, it's an outage: keep backing off without counting. A restart resets the counts, which only delays parking.
   - `Outbox:MaxAttempts` joins `OutboxOptions` and its validator (≥ 1).
3. **Relay change (`OutboxRelayService.HandleFailureAsync`, the one method 03 kept for this).**
   - Permanent (or the poison guard fired): in one transaction, `INSERT INTO collections.outbox_dead … SELECT … FROM collections.outbox WHERE id = @id` and `DELETE FROM collections.outbox WHERE id = @id`. Log an error with the row id, type, user and error. Then continue with the next row at once (no backoff, no reset of the batch).
   - Transient: unchanged from 03 (back off, retry from that row).
4. **Replay on startup.** When the relay becomes leader, before its first batch: `SELECT collections.replay_dead_outbox()`, and log the count when it is above 0. A deployment usually carries the fix (C# and `outbox.sql` both update on startup), so most dead rows clear themselves. Manual replay is the same SQL in pgAdmin.
5. **Observability.** A third gauge on the outbox meter: `collections.outbox.dead` (row count of `collections.outbox_dead`, same 10 s query). Anything above 0 means a bug to fix. Dead rows are never deleted automatically.
6. **Tests.**
   - Unit (`CollectionsService.Tests`): `OutboxFailurePolicy` classifies each error kind; the poison guard parks only after `MaxAttempts` with Kafka reachable.
   - Integration (`CollectionsService.IntegrationTests`, real Postgres, no Kafka):
     - `replay_dead_outbox` with a card that still exists → one outbox row with the card's current version and payload.
     - With a deleted card → no row.
     - With a delete row → re-inserted with the same `event_id`.
     - The dead table is empty afterwards.
     - The relay with a substituted `IProducer<string, byte[]>` that refuses one row with `MsgSizeTooLarge`: that row is parked, the user's later rows and other users' rows are produced in id order, and the outbox ends empty.

## Scope Limits
- No admin API or UI for dead rows: pgAdmin and the replay function are enough for now.
- No Kafka dead-letter topic. Postgres holds the dead rows, because Kafka may be the thing that is failing, and SQL makes them easy to inspect and replay.
- No reconciliation job between a consumer and the API. It belongs to the first consumer feature (see STATUS).
- Kafka outages still pause the relay for everyone (03). That is not a row bug, and it recovers on its own.

## Dependencies
- 03 (the relay and its `HandleFailureAsync` hook).
- 01 (the payload functions the replay reuses).

## Check When Done
- [ ] The unit and integration tests above pass.
- [ ] **Poison row.** `INSERT INTO collections.outbox (user_id, type, entity_id, version, payload) VALUES ('<your sub>', 'NOT_A_TYPE', 'x', 0, '{}');`, then make 3 changes in the web app. The 3 events arrive on the topic within a few seconds, `collections.outbox_dead` holds the bad row with its error, the dead gauge shows 1, and the log has one error naming it.
- [ ] **Too large.** `PUT api/Collections/{id}` with a 2 MB `description`: the `COLLECTION_UPDATED` is parked as a message-size error, and the next changes still arrive.
- [ ] **Replay.** Fix the bad row (`UPDATE collections.outbox_dead SET type = 'COLLECTION_UPDATED', entity_id = '<a real collection id>' …`) and restart the service: the log reports 1 replayed row, the topic gets a `COLLECTION_UPDATED` with that collection's current version, and the dead table is empty.
- [ ] **Outage is not poison.** Stop Kafka and make 5 changes: nothing is parked (the dead table stays empty), and all 5 arrive after Kafka is back.
- [ ] `CLAUDE.md` (outbox bullet): the dead-letter table, the permanent/transient split, replay on startup, the dead gauge, and "consumers apply by per-entity version".
- [ ] `CollectionsDB/README.md`: `outbox_dead` in the data model, and a dead-letter row in the Events section's crash table.
