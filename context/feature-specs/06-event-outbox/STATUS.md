# 06 – Event outbox (Kafka) — status

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 02 | [Event contract](02-event-contract.md) | Contract (`contracts/schemas/events.yaml`) | – | ✅ Done | [#88](https://github.com/Assaviv/SaveApp/pull/88) |
| 01 | [CAP outbox: Kafka, CAP, publishing](01-cap-outbox.md) | Backend (`CollectionsDB/src/Services/Events/`, repository) + AppHost | 02 | ✅ Done (`aspire run` with Kafka UI, the trace and the diagram not checked yet) | [#89](https://github.com/Assaviv/SaveApp/pull/89) |
| 03 | Hardening after verification: text never shortened in events (150,000 characters per card), topic partitions, `gave_up` count, no `null` event fields ([PROBLEMS.md](PROBLEMS.md) #3, #7, #15–17) | Backend + Contract + UI + Android | 01 | 🟨 In review | [#90](https://github.com/Assaviv/SaveApp/pull/90) |

Legend: ⬜ Not started · 🟨 In review · ✅ Done · ⏸ Deferred

Every known problem of this design, with the chosen solution, alternatives, costs and trade-offs: [PROBLEMS.md](PROBLEMS.md).

## Context
RAG, embeddings and suggestions all live inside CollectionsService today. To move them out later, other services need a **reliable feed of every user change**: each card or collection that is created, updated, moved or deleted. This feature adds a **transactional outbox** with the CAP library. Each change and its event are stored in the same Postgres transaction, and CAP publishes the event to Kafka. A crash loses no event, a Kafka outage never slows a user write, and one failing message blocks nobody. Moving any feature out of the service is not part of this feature.

## History
The first design wrote the outbox with Postgres triggers and a hand-written relay plus dead-letter table (PR #87, closed). It was replaced by CAP after a spike: CAP gives the outbox, retries, failure storage and tracing out of the box. In exchange, events come from the repository code, and there is no ordering. Consumers already had to ignore order (02).

## Key decisions
- **CAP is the outbox** (`DotNetCore.CAP` + Kafka + PostgreSql). `PublishAsync` runs inside the write's transaction, so the change and its message commit or roll back together.
- **Every repository write publishes its own event(s),** in the same transaction (8 methods in `EfCollectionsRepository`). Versions come from the saved row or, for deletes, from the tombstone the existing trigger wrote, so an event's `version` is the number `GET api/Sync/changes` returns.
- **Events carry the full state, minus media** (`valueOmitted: true`). Text is never shortened, because a search service will be fed from the events. A consumer that needs the media calls the API.
- **One topic, keyed by user:** `collections.events.v1`, key = `userId` (`cap-kafka-key` header).
- **Parallel send is required:** without `EnablePublishParallelSend`, every commit waits on Kafka.
- **Retries are for outages, not bugs.** CAP retries every failure alike, so failures retrying can't fix are prevented before publishing (media stripped, a text limit). Outages retry for about a day, then messages stay `Failed` for 90 days, are counted by a gauge, and are requeued with one SQL statement.
- **No ordering, at-least-once.** Consumers apply events by per-entity version, keep delete tombstones and accept unknown parents (02).
- **Embeddings emit nothing.** `card_embeddings` is internal derived data, not a user change.

## Out of scope, planned for
- Moving RAG / embeddings (and later Suggest) into a service that consumes these events, with service-to-service auth for its API calls (media), its own consumer dead-letter topic (`collections.events.v1.<consumer>.dlq`) and a reconciliation job against the API.
- The CAP dashboard, for browsing and requeuing failed messages.
- `UseStorageLock`, if the service ever runs as several instances (only to avoid duplicates, which are harmless).
- Backfilling a new consumer: the topic keeps the default retention, so a new consumer starts from a full read of the API, then follows the topic.
- AsyncAPI docs or a schema registry. For now the event shape lives in `contracts/` like every other wire shape.
- Events for future user-owned tables (e.g. analytics metrics): each new table publishes from its own repository in its own feature.

## Branches
- Feature branch: `feat/event-outbox`. It holds these specs.
- Each sub-feature gets its own branch from the feature branch, and a PR **into `feat/event-outbox`**, not into `main`.
- 02 first; 01 starts once 02 is merged into the feature branch.
- When both are done, one PR merges `feat/event-outbox` into `main`.
