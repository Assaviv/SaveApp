# 05 – Load a collection on open (client + API)

## Goal
A new device downloads collection metadata only. The first time the user opens a collection, the client downloads all its cards in one request. After that the collection stays loaded: it is kept up to date by sync, not reloaded. This works the same on web and mobile.

## Implementation
1. Backend: change `GET api/Collections` to return metadata only, as `CollectionMetadataResponse[]` (the same type `changes` uses, with no `cards` field). `GetCollectionsAsync` no longer includes cards. `GET api/Collections/{id}` keeps returning all cards (02).
2. `CollectionsDB` (HTTP) gains `collection(id)` for `GET api/Collections/{id}`.
3. New `libs/data-access/src/lib/apply-changes.ts`, with the pure function `applyCollectionCards(db, collectionId, cards, locked)`:
   - Store each card unless it is locked (its ID is in the outbox) or the local copy has the same or a newer version.
   - Don't delete local cards missing from the response. Before the first load, a collection only gets cards from local edits (locked) or from a sync during the load, which is newer than the response. Deletions arrive as tombstones through `changes`.
4. `mergeRemoteCollections` now merges only collection metadata.
   - New collections start with `cardsLoaded = false`.
   - Existing collections keep their cards and their `cardsLoaded` flag. Collections that are gone are still dropped.
5. `CollectionsApi` and `DexieCollectionsDB` gain `loadCards(collectionId): Promise<void>`, which the facade passes through.
   - It does nothing if the collection is already loaded or a load for it is already running.
   - **It sets `cardsLoaded = true` before sending the request.** A sync that runs while the request is in flight then stores this collection's changed cards instead of ignoring them, and the version check stops the older response from overwriting them. If the request fails, it sets the flag back to `false`, so the next open tries again.
6. Opening a collection calls `facade.loadCards(id)` from `libs/feature-cards/src/lib/cards-view/cards-view.component.ts`, which web and mobile both use to show a collection's cards.
7. The inbox loads on start-up, because the Android share drain and the sidebar drop targets need it.
8. A card created or moved into a collection that isn't loaded yet goes at the local end (`lastRank`). Add the comment `shortcut: end of an unloaded collection is a guess, the server's next version decides`.
9. All sync I/O is gated on one stream, `SYNC_ACTIVE` (`sync-active.ts`, replacing `canSync()`): `DataAccessConfig.syncEnabled$` (signed in or auth off; absent = always) combined with the device being online.
   - The background sync is `active$.pipe(switchMap(on => on ? merge(of('now'), triggers) : EMPTY))`. While inactive no request is sent: no poll, no visible trigger, no upload, no load. Changes wait in the outbox.
   - `loadCards(C)` while inactive leaves `cardsLoaded` alone and adds C to a pending set. When `active$` turns true, a sync pass runs first, then every pending load (and the inbox). A failure while active waits for the next trigger; there is no retry loop.
   - The `online` trigger and the `syncOnOnline` option are removed (`active$` covers them), and mobile's `SyncOnLoginService` is deleted (signing in turns `active$` on).

## Scope Limits
- Don't add delta sync or the watermark (that's 06). In this step, edits made on other devices to already-loaded collections don't show up at all, not even after a reload, because `cardsLoaded` is persisted. They arrive once 06 lands. That's acceptable for now.
- Don't page cards inside a collection, and don't page the collection list.
- Don't add a scroll sentinel, an `inViewport` directive or prefetching.
- Don't touch RAG or chat.

## Dependencies
- Sub-features 02 and 04. No new packages.

## Check When Done
- [x] `apply-changes.spec.ts` (fake-indexeddb) covers:
  - all cards are stored
  - a card stored by a sync during the load is kept, not deleted
  - a locked card is not overwritten or deleted
  - an older version doesn't overwrite a newer one
  - a failed load sets `cardsLoaded` back to `false`
  - nothing is requested while sync is inactive (neither a sync nor a load)
  - turning active runs one sync pass, then the loads requested while inactive
  - going inactive stops the poll
- [ ] Fresh browser profile:
  - collections show at once with no cards downloaded (network tab)
  - opening a collection makes one `GET api/Collections/{id}`
  - opening it again makes none
- [ ] The same works on Android, and an offline share lands in the inbox.
- [ ] Drag-reorder and moving a card to a sidebar collection (including one that isn't loaded yet) still work.
- [x] READMEs, the Mermaid diagrams and CLAUDE.md (data-access section) are updated.
