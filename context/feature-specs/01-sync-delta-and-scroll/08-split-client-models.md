# 08 – Split client models: collection metadata vs cards (client)

## Goal
The client reads and re-renders only what changed. With load-on-open (05) and delta sync (06), collections and cards change independently, but the client still builds one nested tree, `DBCollection { …, cards: Card[] }`. Every write re-reads every collection and every card, and every open card list re-renders. After this change:
- the collection list is a live query over the `collections` table alone
- each open collection's cards are a live query over its `[collectionId+rank]` range

So a card edit in B doesn't re-run A's query, and doesn't touch the sidebar.

```
collections table ─ liveQuery ─► collections$()       : CollectionMetadata[]  (sidebar, inbox$, drop targets)
cards [collectionId+rank] range ─ liveQuery ─► cards$(collectionId) : Card[]  (the open collection only)
```

## Implementation
1. Models (`libs/shared/models`): move `CollectionMetadata` (`id`, `title`, `description`, `emoji`, `kind?`, `version?`) into `@save-app/models`, and use it in place of `DBCollection` everywhere. Delete `DBCollection` and its `cards` field. `CollectionsDB` (HTTP) and `apply-changes.ts` import the shared type instead of their local alias.
2. `CollectionsApi`:
   - Replace `retrieveCollections(): Observable<DBCollection[]>` with `collections$(): Observable<CollectionMetadata[]>` and `cards$(collectionId): Observable<Card[]>`.
   - `insert` takes `CollectionMetadata`, because new collections are always created empty.
3. `DexieCollectionsDB`:
   - `collections$()` is a `liveQuery` over `collections.orderBy('position')`, without the `position` and `cardsLoaded` fields.
   - `cards$(id)` is a `liveQuery` over `cards.where('[collectionId+rank]').between([id, Dexie.minKey], [id, Dexie.maxKey])`, mapped to `Card[]`. This is the same `(rank, id)` order as today.
   - Delete `readCollections()` and its full-table join.
   - Both streams start the background sync the same way `retrieveCollections()` does today.
   - Cache one shared stream per collection ID only if a spec shows duplicate subscriptions. Otherwise don't add a cache.
4. `CollectionsFacade`:
   - `collections$` and `inbox$` are built from `api.collections$()`, keeping `pinInboxFirst`. `collectionList$` stays.
   - `cards$(id)` delegates to `api.cards$(id)`.
   - `insertCollection` sends metadata only.
   - `deleteCollection` keeps refusing the inbox, using the metadata list.
   - `hasUnsyncedChanges$` keeps working.
5. Update callers and specs. The UI already uses only `facade.cards$(id)`, `collectionList$` and `inbox$`, so app components shouldn't need changes. grep `apps` and `libs` for `DBCollection`, `retrieveCollections` and `.cards` on collections, and fix every use.
6. Keep `dexie-collections-db.ts` from growing. If a mapper is needed, put it next to the store in a small file.

## Scope Limits
- Don't change sync, `apply-changes.ts` logic, the outbox, `SYNC_ACTIVE`, or any backend code.
- Don't add a "not fully downloaded" UI hint. That can come later: `cardsLoaded` can be exposed then.
- Don't remove `Collection.collectionType` (deprecated), and don't touch other UI models. That's a separate cleanup.
- Don't add virtual scrolling or paging.

## Dependencies
- Sub-feature 06 (it edits the same files). No new packages.

## Check When Done
- [x] Specs (fake-indexeddb):
  - editing a card in collection B doesn't emit from `cards$(A)` or from `collections$()`
  - `cards$(A)` emits A's cards in `(rank, id)` order, and again after a change in A
  - renaming or adding a collection emits from `collections$()` but not from any `cards$`
  - the facade still pins the inbox first and refuses to delete it
- [x] `npx jest -c libs/data-access/jest.config.ts --runInBand` and the `feature-cards` / `feature-collections` specs pass. `nx lint data-access` has no new errors, and both apps type-check and build.
- [x] No `DBCollection` or `readCollections` is left in `apps/` or `libs/`.
- [ ] Web and Android: the sidebar, opening a collection, reorder, moving a card to a sidebar collection, the inbox and the share all work as before.
- [x] `SaveApp-UI/README.md` (the data-access section and its diagram) and CLAUDE.md (the data-access paragraph) are updated.
