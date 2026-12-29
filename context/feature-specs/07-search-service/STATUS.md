# 07 – Search service — status

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 01 | Search index, copied next to the old code | – | – | ❌ Dropped, now part of 02 | [#94](https://github.com/Assaviv/SaveApp/pull/94) (closed) |
| 02 | [Move search and embeddings](02-move-search.md) | SearchService (new) + CollectionsService + Gateway + AppHost + `SaveApp.Llm` (new) | 03 | 🟨 In review | [#97](https://github.com/Assaviv/SaveApp/pull/97) (replaces [#96](https://github.com/Assaviv/SaveApp/pull/96), the old design, closed) |
| 03 | [Source thumbnails from the local store](03-local-thumbnails.md) | Client (`libs/data-access`, `libs/feature-chat`) | – | 🟨 In review | [#95](https://github.com/Assaviv/SaveApp/pull/95) |

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ❌ Dropped

Rewritten on 2026-12-29, after the review of #94. That PR copied the code instead of moving it, used CAP to consume and stored a copy of every card. Leftover notes: [NOTES.md](NOTES.md).

## Context
CollectionsService embeds each card inside the write request and answers the chat itself. A slow embedder slows every card write, and a card whose embedding failed is never embedded again. Feature 06 already publishes every change to Kafka, so this work can move to a service that processes those events.

```
write → CollectionsService → commit + outbox → Kafka collections.events.v1 → SearchService → embed → search.card_embeddings
chat  → gateway /api/RAG/** → SearchService → nearest vectors → cards from the read view → Ollama answer (SSE)
```

## Key decisions
- **CollectionsService commits the state between client and server, then streams events.** Backend work such as embedding happens afterwards and is eventually consistent. It never slows down or blocks a write.
- **CAP only where the outbox is,** in CollectionsService. SearchService is a plain Kafka consumer with manual commit.
- **A move in one PR,** not a copy and a later delete.
- **No copy of the cards.** SearchService stores vectors. Search reads the found cards from CollectionsService's read view. The consumer never reads the cards.
- **Versions solve the order.** Events can arrive in any order, so an event is applied only if its version is higher than the stored one. A delete keeps an emptied row with its version, pruned after 14 days.
- **No foreign key to `collections.cards`.** Deletes come from events like every other change.
- **An outage stops the consumer; one bad card doesn't.** While Ollama or Postgres is down, SearchService stops consuming and the events wait in Kafka. A card that fails on its own is retried 3 times from memory, with exponential backoff and jitter, while other cards go on. What still fails goes to a dead-letter topic with a metric, so a bug is seen and fixed quickly.
- **Embed only when the text changed,** by a hash of the text.
- **Uploaded media is not in the chat's `cards` event.** The UI takes thumbnails from its local store (03).
- **One vector per card, as before.** nomic-embed-text reads at most 2,048 tokens, so only the start of a long card can be found.
- No backward compatibility (pre-production).

### Considered and rejected
- **Reading the card's current state for each event:** needs no versions, but ties the consumer to the cards table.
- **A cascading foreign key:** needs no delete events, but puts search inside CollectionsService's write.
- **Deleting the row for real:** a late event would store the vector of a deleted card again.
- **Waiting on every failed event:** less code, but one bad card would hold up every card after it.
- **A retry topic:** Kafka reads in order, so retries would wait behind each other. During an outage every event would move there and come back at once.
- **A retry table in Postgres:** never blocks, but needs a table and a loop, and holds card text.
- **Ordered delivery:** CAP sends in parallel and retries later, so it would need a new outbox.

## Known limits
- **There is no way to reindex every card.** Kafka keeps events for 7 days, so older cards can't be read from it again. An outage that long isn't realistic, since the lag metric shows a problem within minutes. A reindex is needed when the embedding model changes, when the vector table is lost, or when a bug stored wrong vectors. The usual solution is an operation in CollectionsService that publishes every card again; the consumer would not change. Not built, since there is no production data. **Add it before there are real users.**
- **Reset the Postgres and Kafka volumes together.** A new Kafka next to an old database has no events for the existing cards.
- **While Ollama is down, no new card becomes searchable,** and edited cards are found by their old text. They catch up once it is back.
- **Nothing sends alerts,** and dead-lettered events are resent by hand. The Aspire dashboard only shows the metrics.

## Out of scope, planned for
- Splitting long cards into chunks, so all of their text can be found.
- Moving Suggest.
- Keyword or hybrid search.
- Feeding AnalyticsService from the events.

## Related maintenance notes
- `06-missing-embeddings-never-backfilled`: solved by 02.
- `07-rag-query-no-length-limit`: still open. The controller it names moves to SearchService.

## Branches
- Feature branch: `feat/search-service`. Sub-feature PRs go **into it**, not into `main`.
- 03 (#95) merges first, then 02 (#97). Then one PR merges `feat/search-service` into `main`.
