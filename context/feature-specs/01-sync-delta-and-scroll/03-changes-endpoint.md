# 03 – Changes endpoint (backend API)

## Goal
`GET api/Sync/changes?since=V` returns only what changed for the user after version V: collections, cards and deletions, in version order and in pages. `since=0` is the new-device handshake.

## Implementation
1. Add `SyncController` (`api/Sync`) and `SyncService` in `Application/`, with the queries in the repository.
2. Add `GET api/Sync/changes?since={v}&limit=500`, with `limit` clamped to 1–1000.
3. Query three tables (collections, cards, tombstones), each `where version > since order by version take limit + 1`. They all draw from one counter, so they merge into one list without collisions. Keep the first `limit` rows.
   - `version` = the last kept row's version, or the user's current counter if there are none.
   - `hasMore` = true if any row was left over.
   - Example: since=40, limit=3; cards 41, 43, 44, 47 and collections 42, 46 merge to 41, 42, 43, so `version` = 43 and `hasMore` = true.
4. Return `ChangesResponse { version, hasMore, reset, collections: CollectionResponse[] (metadata only, with version), cards: CardResponse[], deleted: { kind, id, collectionId?, version }[] }`.
5. Reset: when `since == 0`, return `reset = true`, `version` = the user's current counter, **all** collections as metadata, and no cards or deletions. Read the counter and the collections in one transaction, so that version is exact.
6. Call `EnsureInboxAsync` first, as the current GET does, so a new user's inbox exists.

## Scope Limits
- Don't remove `GET api/Collections` (that's 06).
- Don't touch the client (that's 06).
- Don't add tombstone purging or `purged_before` (that's 07).
- Don't return cards on reset. Cards come from paging (02).

## Dependencies
- Sub-feature 01.

## Check When Done
- [ ] `since=0` → `reset: true`, every collection, no cards, `version` = V.
- [ ] Edit a card → `since=V` returns only that card, with its new version.
- [ ] Delete a collection with 2 cards → the next pull lists 3 deletions.
- [ ] 7 changes with `limit=3` → pages of 3, 3, 1, with no gaps or duplicates, and `hasMore` false on the last.
- [ ] One user's changes never appear for another.
- [ ] `CollectionsDB/README.md` (with a Mermaid sequence diagram for sync) and CLAUDE.md are updated.
