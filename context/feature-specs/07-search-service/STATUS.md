# 07 – Search service — status

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 01 | [Search index fed from Kafka](01-search-index.md) | SearchService (new) + AppHost + CI | – | 🟨 In review | [#94](https://github.com/Assaviv/SaveApp/pull/94) |
| 02 | [Move search and answers](02-move-search.md) | SearchService + CollectionsService + Gateway + Contract + `SaveApp.Llm` (new) | 01, 03 | ⬜ Not started | |
| 03 | [Source thumbnails from the local store](03-local-thumbnails.md) | Client (`libs/data-access`, `libs/feature-chat`) | – | ⬜ Not started | |

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ⏸ Deferred

## Context
CollectionsService embeds each card inside the write request, stores the vector in `card_embeddings`, and answers `POST api/RAG/search`. A slow embedder slows every card write, and a card whose embedding failed is never embedded again. Feature 06 publishes every change to Kafka. This feature uses that stream to move embeddings, vector search and the RAG answer into a new **SearchService**.

```
write → CollectionsService → outbox → Kafka collections.events.v1 → SearchService → embed → schema search
chat  → gateway /api/RAG/** → SearchService → pgvector search → Ollama answer (SSE)
```

## Key decisions
- **.NET 10,** in `SearchService/` (`src/`, `tests/`, namespace `SaveApp.Search`), port 5058. The RAG code moves with its tests.
- **Vectors from Kafka, cards from the read view.** Events tell SearchService what to embed. It stores the vector and a hash of the text, no copy of the card. Search (02) reads the found cards from CollectionsService's read view. It never calls CollectionsService, so search works while that service is down.
- **Deletes cascade in the database.** `search.card_embeddings` has a foreign key to `collections.cards` with `ON DELETE CASCADE`, so there are no tombstones to keep or purge.
- **Shared Postgres, own schema:** schema `search`, role `search_service`. The role may reference `collections` tables (for the foreign key). 02 adds it to `shared_reader`.
- **One vector per card, as today.** nomic-embed-text reads at most 2,048 tokens. Checked on 2026-12-28: for a 150,000-character text, Ollama cut the input at 2,048 tokens and returned a vector without an error (about 5 s on the dev laptop). Only the start of a longer card can be found.
- **Search is eventually consistent.** A new card becomes searchable shortly after it is saved, once its event is consumed and embedded.
- **Card writes no longer wait for the embedder.**
- **The endpoint keeps its path and SSE events.** One visible difference: uploaded media is missing from the `cards` event, so the UI takes thumbnails from its local store (03).
- **Suggest stays in CollectionsService.** It reads no card data from the database.
- **No rebuild.** There is no production data, so nothing has to be backfilled. See "Known limits".
- No backward compatibility (pre-production). `InitialCreate` is regenerated in 02.

## Known limits
- **Kafka keeps events for 7 days (its default).** A card whose last change is older than that is missing from search if the service first starts next to existing data, is down for over 7 days, or loses its schema. The card comes back at its next change. The fix, if it is ever needed, is an operation in CollectionsService that republishes every card to the same topic; SearchService would not change.
- **Reset the Postgres and Kafka volumes together** when `IsPersistent` is on. A new Kafka next to an old database has no events for existing cards.

## Out of scope, planned for
- Splitting long cards into chunks, so all of their text can be found. Every card must then be embedded again.
- Moving Suggest.
- Keyword or hybrid search.

## Related maintenance notes
- `06-missing-embeddings-never-backfilled`: solved by 01 and 02 (a failed embedding is retried, and old text never stays paired with a new vector or the reverse).
- `07-rag-query-no-length-limit`: still open. The controller it names moves to SearchService in 02.

## Branches
- Feature branch: `feat/search-service`. It holds these specs.
- Each sub-feature gets its own branch from the feature branch, and a PR **into `feat/search-service`**, not into `main`.
- 01 and 03 can run in parallel. 02 starts when both are merged.
- When all are done, one PR merges `feat/search-service` into `main`.
