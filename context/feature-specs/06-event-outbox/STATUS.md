# 06 – Event outbox (Kafka) — status

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 01 | [Outbox table and triggers](01-outbox-table-and-triggers.md) | Backend DB (`CollectionsDB/src/Persistence/Sql/`) | – | 🟨 In review | [#87](https://github.com/Assaviv/SaveApp/pull/87) |
| 02 | [Event contract](02-event-contract.md) | Contract (`contracts/schemas/events.yaml`) | – | 🟨 In review | [#88](https://github.com/Assaviv/SaveApp/pull/88) |
| 03 | [Kafka and the outbox relay](03-kafka-and-relay.md) | Backend (`CollectionsDB/src/Services/Events/`) + AppHost | 01, 02 | ⬜ Not started | |
| 04 | [Dead-letter table](04-dead-letter-queue.md) | Backend DB + relay | 03 | ⬜ Not started | |

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ⏸ Deferred

Every known problem of this design, with the chosen solution, alternatives, costs and trade-offs: [PROBLEMS.md](PROBLEMS.md).

## Context
RAG, embeddings and suggestions all live inside CollectionsService today. To move them out later, other services need a **reliable feed of every user change**: each card or collection that is created, updated, moved or deleted. This feature adds a **transactional outbox**. Every change writes an outbox row in the same Postgres transaction as the change itself, and a relay publishes those rows to a Kafka topic. A crash at any point loses no event, and a bug in one event blocks no one. Moving any feature out of the service is not part of this feature.

## Key decisions
- **Postgres triggers write the outbox,** following the existing pattern of the version and tombstone triggers (`sync_versioning.sql`). They catch every write path: EF `SaveChanges`, `ExecuteUpdate` / `ExecuteDelete`, raw SQL, and cascade deletes (deleting a collection deletes its cards inside Postgres, where EF never sees them). The trigger runs inside the writer's transaction, so the change and its event commit or roll back together.
- **The payload is built in the contract shape by SQL functions with explicit keys,** never `to_jsonb(row)`. A column rename can't change the event, and the relay only deserializes it.
- **Events carry the full state, minus media and oversized values.** A card event carries the `CardResponse` after the change. Base64 `data:` URLs are removed (an IMAGE value; an AUDIO `src` / `cover`), a value over 256 KB becomes `null`, and `valueOmitted: true` is set. A consumer that needs the full value calls the API. Media cards can be 20 MB, and Kafka's default message limit is about 1 MB.
- **One topic, keyed by user.** The topic is `collections.events.v1`, with key = `userId`. A user's events land in one partition, normally in the user's version order.
- **Per-user order comes from the existing counter lock.** The outbox row is inserted while the transaction holds the user's `user_versions` row lock. For one user, outbox id order, commit order and `version` order are therefore the same.
- **One active relay.** A session advisory lock picks one relay across instances. It runs without a long transaction, and every call has a timeout. Parallel relays (`SKIP LOCKED`) would reorder each user's events all the time.
- **At-least-once delivery, never at-most-once.** A row is deleted only after Kafka acknowledged it (and every row before it). A crash between the ack and the delete resends it.
- **No row blocks anyone.** A row that fails for good is parked in `collections.outbox_dead` (04), and the relay goes on. Parked rows are replayed as the entity's current state after a fix. Only a Kafka outage pauses the relay, for everyone and with no loss.
- **Consumers must not depend on order.** Since a replayed event can arrive after newer ones, the contract (02) requires consumers to apply events by **per-entity version** (ignore ≤ last, keep delete tombstones, allow unknown parents). That also makes duplicates harmless.
- **Kafka down never fails a user write.** The API writes only to Postgres. Rows wait in the outbox and are sent when Kafka is back.
- **Embeddings emit nothing.** `card_embeddings` is internal derived data, not a user change.

## Out of scope, planned for
- Moving RAG / embeddings (and later Suggest) into a service that consumes these events, with service-to-service auth for its API calls (full values, media) and a reconciliation job against the API.
- **Scaling the relay by sharding per user:** `Outbox:Shards` = N relays, relay k holds advisory lock `collections:outbox_relay:k` and sends only rows with `abs(hashtext(user_id)) % N = k` (with an expression index). Each user still has one relay, so the order holds. Change N only with an empty outbox. Not needed at this app's volume.
- Backfilling a new consumer: the topic keeps the default retention, so a new consumer starts from a full read of the API, then follows the topic.
- Trace propagation (`traceparent` in Kafka headers, from the writing request to the consumer).
- AsyncAPI docs or a schema registry. For now the event shape lives in `contracts/` like every other wire shape.
- `LISTEN/NOTIFY` to wake the relay instead of polling every second.
- Outbox triggers for future user-owned tables (e.g. analytics metrics): each new table gets them in its own feature.

## Branches
- Feature branch: `feat/event-outbox`. It holds these specs.
- Each sub-feature gets its own branch from the feature branch, and a PR **into `feat/event-outbox`**, not into `main`.
- 01 and 02 can run in parallel; 03 starts once both are merged into the feature branch; 04 starts once 03 is merged.
- When every sub-feature is done, one PR merges `feat/event-outbox` into `main`. Don't merge it to `main` with 03 and without 04: 03 alone still lets one bad row block every user.
