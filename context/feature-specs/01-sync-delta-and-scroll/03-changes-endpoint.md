# 03 – Changes endpoint (backend API)

## Goal
`GET api/Sync/changes?since=V` returns only what changed for the user after version V: collections, cards and deletions, in version order and in pages. `since=0` is the new-device handshake.

## Implementation
1. Add `SyncController` (`api/Sync`) and `SyncService` in `Application/`, with the queries in the repository.
2. Add `GET api/Sync/changes?since={v}&limit=500`, with `limit` clamped to 1–1000.
3. Run every read of one request, including the counter read and the reset path, inside **one `REPEATABLE READ` transaction** (`db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead)`), so all of them see the same snapshot. See [Design note: one snapshot per request](#design-note-one-snapshot-per-request).
4. Query three tables (collections, cards, tombstones), each `where version > since order by version take limit + 1`. They all draw from one counter, so they merge into one list without collisions. Keep the first `limit` rows.
   - `version` = the last kept row's version, or the user's current counter if there are none.
   - `hasMore` = true if any row was left over.
   - Example: since=40, limit=3; cards 41, 43, 44, 47 and collections 42, 46 merge to 41, 42, 43, so `version` = 43 and `hasMore` = true.
5. Return `ChangesResponse { version, hasMore, reset, collections: CollectionMetadataResponse[] (no cards field, with version), cards: CardResponse[], deleted: { kind, id, collectionId?, version }[] }`.
6. Reset: when `since == 0`, return `reset = true`, `version` = the user's current counter, **all** collections as metadata, and no cards or deletions. The counter and the collections are read in the same snapshot (step 3), so that version is exact.
7. Call `EnsureInboxAsync` first, before the read transaction starts, as the current GET does, so a new user's inbox exists.

## Design note: one snapshot per request

**Problem.** Postgres runs at `READ COMMITTED` by default, so each statement sees the data as of the moment that statement starts. `changes` runs three queries, which can therefore see three different points in time, and the client can lose a change for good:
1. The collections query runs while the transaction holding collection v49 hasn't committed yet, so v49 isn't returned.
2. v49 commits, then card v50 commits.
3. The cards query runs and returns card v50.
4. The response returns `version = 50`. The client's next call sends `since=50`, so collection v49 is never delivered.

The per-user counter lock only makes commits happen in version order. A reader can still read different tables at different moments. The reset path has the same issue: the counter and the collections would be read at different moments, so the returned version could cover a change the collections list doesn't include.

**Solution (chosen): one `REPEATABLE READ` read-only transaction per request.** All statements in it share one snapshot, taken at its first statement. Because commits happen in version order, that snapshot holds every version up to some point and none after it, which is exactly what a watermark needs.
- ✅ A small change: one `BeginTransactionAsync(IsolationLevel.RepeatableRead)` around existing EF LINQ queries.
- ✅ It covers every read in the request (collections, cards, tombstones, the counter), including the reset.
- ✅ A read-only transaction can't hit a serialization error, so no retry code is needed.
- ⚠️ A small cost: the transaction stays open during the 3–4 queries, which delays vacuum slightly. Requests are short, so this doesn't matter in practice.
- ⚠️ Anyone adding a query to this endpoint later must keep it inside the transaction. Leave a one-line comment.

**Alternative: one SQL statement (`UNION ALL` over the three tables).** A single statement always sees one snapshot, even at `READ COMMITTED`.
- ✅ No explicit transaction.
- ❌ The three tables have different columns, so the result needs a common shape (or a `jsonb` column) and raw SQL instead of EF LINQ, and every row has to be mapped by hand.
- ❌ The counter read and the reset path still need their own handling.

**Alternative: send a safe watermark instead.** The server would return `min(last version seen per table)` instead of the last row's version, and accept that some rows are re-sent.
- ✅ No transaction.
- ❌ It is more subtle: tables with no rows, and a version jump that can't be closed while a write is still open, both need special cases. It also still doesn't fix the reset race.

## Scope Limits
- Don't remove `GET api/Collections` (that's 06).
- Don't touch the client (that's 06).
- Don't add tombstone purging or `purged_before` (that's 07).
- Don't return cards on reset. Cards come from loading the collection on open (05).

## Dependencies
- Sub-feature 01.

## Check When Done
- [x] `since=0` → `reset: true`, every collection, no cards, `version` = V.
- [x] Edit a card → `since=V` returns only that card, with its new version.
- [x] Delete a collection with 2 cards → the next pull lists 3 deletions.
- [x] 7 changes with `limit=3` → pages of 3, 3, 1, with no gaps or duplicates, and `hasMore` false on the last.
- [x] One user's changes never appear for another.
- [x] The handler runs at `REPEATABLE READ`: the SQL log shows `BEGIN ISOLATION LEVEL REPEATABLE READ` (or the equivalent) around the queries, and the reset path uses the same transaction.
- [x] `CollectionsDB/README.md` (with a Mermaid sequence diagram for sync) and CLAUDE.md are updated.
