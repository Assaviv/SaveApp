# 05 – Scroll paging (client + API)

## Goal
A new device downloads collection metadata only. Cards appear page by page as the user scrolls a collection, on web and mobile.

## Implementation
1. Backend: change `GET api/Collections` to return metadata only. `GetCollectionsAsync` / `CollectionsWithCards` no longer include cards, and `CollectionResponse` gains `version`.
2. `CollectionsDB` (HTTP) gains `cardsPage(collectionId, after?: {rank, id}, limit?)` for endpoint 02.
3. New `libs/data-access/src/lib/apply-changes.ts`, with the pure function `applyCardsPage(db, collectionId, page, locked)`:
   - store each card unless it is locked (its ID is in the outbox) or its local version is newer
   - set `cardsAfter` to the last card's `(rank, id)`, and `cardsComplete` to `!hasMore`
4. `mergeRemoteCollections` now merges only collection metadata.
   - New collections start with `cardsAfter = null` and `cardsComplete = false`.
   - It keeps each collection's existing cards and paging state, and still drops collections that are gone.
5. `CollectionsApi` and `DexieCollectionsDB` gain:
   - `loadMoreCards(collectionId): Promise<void>`. It is a no-op if the collection is complete or a load is already running for it.
   - `hasMoreCards$(collectionId)`.
   The facade passes both through.
6. New `inViewport` directive in the `ui` lib, using `IntersectionObserver`.
7. Put a sentinel at the end of the card list in `libs/feature-cards/src/lib/cards-view/cards-view.component.ts` (web) and in `mobile-collection.component` (mobile). When it becomes visible and there are more cards, call `facade.loadMoreCards(id)`. Opening an incomplete, empty collection also loads its first page.
8. Cards created or moved into an incomplete collection go at the local end (`lastRank`). Add the comment `shortcut: end of an incomplete collection is a guess, the server's next version decides`.

## Scope Limits
- Don't add delta sync or the watermark (that's 06). Edits made on other devices to already-loaded cards appear only after a fresh page load in this step. That's acceptable for now.
- Don't page the collection list. Metadata loads all at once.
- Don't add virtual scrolling or prefetching.
- Don't touch RAG or chat.

## Dependencies
- Sub-features 02 and 04. No new packages: `IntersectionObserver` is native.

## Check When Done
- [ ] `apply-changes.spec.ts` (fake-indexeddb) covers:
  - a page is stored and `cardsAfter` / `cardsComplete` are set
  - a locked card is not overwritten
  - an older version is ignored
- [ ] Fresh browser profile: collections show at once, cards load in pages while scrolling (visible in the network tab), and the last page stops requests.
- [ ] The same works on Android.
- [ ] Drag-reorder, move to a sidebar collection and the Android share still work.
- [ ] READMEs, the Mermaid diagrams and CLAUDE.md (data-access section) are updated.
