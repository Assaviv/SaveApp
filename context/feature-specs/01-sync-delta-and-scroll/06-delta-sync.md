# 06 – Delta sync (client + API)

## Goal
A sync pass downloads only what changed since the client's watermark. This replaces the metadata poll.

## Implementation
1. `CollectionsDB` (HTTP) gains `changes(since, limit?)` for endpoint 03, and `retrieveCollections` is removed.
2. Backend: delete `GET api/Collections` and `GetCollectionsAsync`.
3. Store the watermark in Dexie as `meta { key: 'watermark', value }`, defaulting to 0.
4. Add `applyDelta(db, response, locked)` to `apply-changes.ts`:
   - Collections: upsert the metadata and keep `cardsLoaded`. A new collection from another device starts with `cardsLoaded = false` and goes at the end of the local list (`shortcut: no server ordinal in the response, upgrade if devices disagree on order`).
   - Card into collection C: store it when it is newer than the local copy, whatever C is and whether or not C is loaded. This is less code, moves and tombstones just work, and opening C later loads the rest (the version check keeps the newer copy). Before its first open, an unloaded collection holds only recently changed cards. The UI may show a "not fully downloaded" hint from `cardsLoaded` (optional).
   - Deleted card: remove it. Deleted collection: remove it and its local cards.
   - Skip rows whose local version is newer or equal.
   - **Lock by row ID** (the IDs in the outbox), not by collection. Skip locked rows, but still advance the watermark: the outbox write produces a newer version that arrives later.
   - Write the new watermark in the same transaction.
5. Reset (`reset: true`): wipe collections and cards except locked rows, keep the outbox, write all collections with `cardsLoaded = false`, and store the watermark. Collections that were loaded before the reset are re-loaded right after that pass, so the open one does not stay empty.
6. The sync pass becomes: upload the outbox, then loop `changes(watermark)` while `hasMore`. This replaces `mergeRemoteCollections` and the metadata GET. The pass is still driven by `active$` (`SYNC_ACTIVE`): it runs only while active, and pending loads follow it.

## Scope Limits
- Don't purge tombstones, and don't handle `purged_before` (that's 07).
- Don't change the triggers (poll, visible, `syncNow`), the `SYNC_ACTIVE` gate (05: the sync pass runs only while `active$` is true, and once when it turns true) or the outbox upload.
- Don't fix the user-switch bug. Do note in CLAUDE.md that its fix must also clear `meta.watermark`.

## Dependencies
- Sub-features 03 and 05.

## Check When Done
- [x] `apply-changes.spec.ts` covers:
  - a card into a loaded collection is stored
  - a card into an unloaded collection is stored; opening that collection later loads the rest without losing the newer copy
  - a card moved to another collection is stored under the new collection
  - a card into a collection whose load is in flight is stored, and the older load response doesn't overwrite it
  - a locked row is skipped and the watermark still advances
  - a collection tombstone drops its cards
  - reset keeps the outbox
  - an older version never overwrites a newer one
- [ ] Two browsers on one account: an edit in A appears in B on the next pull, and B's response holds only that row.
- [x] An idle poll returns no rows, a tiny response. (Checked with curl: `since=<current>` → `{"version":2,"hasMore":false,"reset":false,"collections":[],"cards":[],"deleted":[]}`.)
- [ ] Offline edits sync, and an Android offline share lands in the inbox after resume.
- [x] READMEs (with the sync sequence diagram) and CLAUDE.md are updated.
