# 06 – Delta sync (client + API)

## Goal
A sync pass downloads only what changed since the client's watermark. This replaces the metadata poll.

## Implementation
1. `CollectionsDB` (HTTP) gains `changes(since, limit?)` for endpoint 03, and `retrieveCollections` is removed.
2. Backend: delete `GET api/Collections` and `GetCollectionsAsync`.
3. Store the watermark in Dexie as `meta { key: 'watermark', value }`, defaulting to 0.
4. Add `applyDelta(db, response, locked)` to `apply-changes.ts`:
   - Collections: upsert the metadata, keeping the paging state.
   - Card into collection C: store it if `C.cardsComplete`, or if `(rank, id) ≤ C.cardsAfter`. Otherwise delete any local copy (it moved past the loaded part, and paging brings it back).
   - Deleted card: remove it. Deleted collection: remove it and its local cards.
   - Skip rows whose local version is newer or equal.
   - **Lock by row ID** (the IDs in the outbox), not by collection. Skip locked rows, but still advance the watermark: the outbox write produces a newer version that arrives later.
   - Write the new watermark in the same transaction.
5. Reset (`reset: true`): wipe collections and cards except locked rows, keep the outbox, write all collections with `cardsComplete = false`, and store the watermark.
6. The sync pass becomes: upload the outbox, then loop `changes(watermark)` while `hasMore`. This replaces `mergeRemoteCollections` and the metadata GET.

## Scope Limits
- Don't purge tombstones, and don't handle `purged_before` (that's 07).
- Don't change the triggers (poll, online, visible, `syncNow`) or the outbox upload.
- Don't fix the user-switch bug. Do note in CLAUDE.md that its fix must also clear `meta.watermark`.

## Dependencies
- Sub-features 03 and 05.

## Check When Done
- [ ] `apply-changes.spec.ts` covers:
  - a card in the loaded part is stored
  - a card past the loaded part is dropped
  - a locked row is skipped and the watermark still advances
  - a collection tombstone drops its cards
  - reset keeps the outbox
  - an older version never overwrites a newer one
- [ ] Two browsers on one account: an edit in A appears in B on the next pull, and B's response holds only that row.
- [ ] An idle poll returns no rows, a tiny response.
- [ ] Offline edits sync, and an Android offline share lands in the inbox after resume.
- [ ] READMEs (with the sync sequence diagram) and CLAUDE.md are updated.
