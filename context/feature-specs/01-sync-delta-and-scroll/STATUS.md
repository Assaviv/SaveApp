# 01 – Sync: delta sync + load on open — status (complete)

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 01 | [Version counter + tombstones](01-version-counter-and-tombstones.md) | Backend DB | – | ✅ Done | [#37](https://github.com/Assaviv/SaveApp/pull/37) |
| 02 | [Versions on collection reads](02-versions-on-collection-reads.md) | Backend API | 01 | ✅ Done | [#38](https://github.com/Assaviv/SaveApp/pull/38) |
| 03 | [Changes endpoint](03-changes-endpoint.md) | Backend API | 01 | ✅ Done | [#39](https://github.com/Assaviv/SaveApp/pull/39) |
| 04 | [Client data-access cleanup](04-client-data-access-cleanup.md) | Client | – | ✅ Done | [#40](https://github.com/Assaviv/SaveApp/pull/40) |
| 05 | [Load a collection on open](05-load-collection-on-open.md) | Client + API | 02, 04 | ✅ Done | [#41](https://github.com/Assaviv/SaveApp/pull/41) |
| 06 | [Delta sync](06-delta-sync.md) | Client + API | 03, 05 | ✅ Done | [#42](https://github.com/Assaviv/SaveApp/pull/42) |
| 07 | [Tombstone vacuum](07-tombstone-vacuum.md) | Backend | 06 | ✅ Done | [#43](https://github.com/Assaviv/SaveApp/pull/43) |
| 08 | [Split client models](08-split-client-models.md) | Client | 06 | ✅ Done | [#44](https://github.com/Assaviv/SaveApp/pull/44) |
| 09 | [Production cleanup](09-production-cleanup.md) | Backend + Client | 08 | ✅ Done | [#45](https://github.com/Assaviv/SaveApp/pull/45) |

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ⏸ Deferred

## Key decisions
- One version counter per user (`user_versions`), bumped by a Postgres trigger on **every** row write. No batching.
- Deletes stay real `DELETE`s, so cascades keep working. An `AFTER DELETE` trigger logs each one in `tombstones`.
- The client's version is a **watermark**: "I have every change up to V for everything I have loaded". It is not a row count.
- Collection metadata loads all at once. A collection's cards load all at once, the first time the user opens it (`GET api/Collections/{id}`), and sync keeps them current after that. There is no paging inside a collection. Scroll paging was dropped on 2026-12-02: collections are small, and it needed a cursor per collection plus a "loaded part" rule in delta sync.
- No backward compatibility (no production yet). The `'remote'` store is removed. Dev databases and devices are assumed to start clean, so there is no migration or upgrade code for old data.
- Client models split (08): the collection list and each collection's cards are separate live queries, so a write re-reads and re-renders only what it touched.
- Out of scope for the whole feature: a public or social feed.

## Branches
- Feature branch: `feat/sync-delta-and-scroll`. It holds these specs.
- Each sub-feature gets its own branch from the feature branch, and a PR **into `feat/sync-delta-and-scroll`**, not into `main`.
- When every sub-feature is done, one PR merges `feat/sync-delta-and-scroll` into `main`.
