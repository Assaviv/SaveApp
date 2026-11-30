# 04 – Client data-access cleanup

## Goal
Prepare `libs/data-access` for paging and delta sync without changing behavior:
- remove the unused `'remote'` store
- make `CollectionsDB` the plain HTTP client the Dexie store uses
- add the new Dexie fields
- add the test dependency

## Implementation
1. Remove the `'remote'` option.
   - Delete `CollectionsStore` and `store` from `config.ts`.
   - Delete the `store` switch from `provide-data-access.ts`, so `CollectionsApi` always binds to `DexieCollectionsDB`.
   - Delete `store` from every app environment file. The rest of the `dataAccess` block stays.
2. `collections-db.ts`: `CollectionsDB` stops implementing `CollectionsApi`.
   - Remove `syncedCardIds`, `cardSynced$`, `hasUnsyncedChanges$` and `syncNow`.
   - Keep the HTTP calls: `retrieveCollections`, the mutations and `moveCard`.
   - Type `REMOTE_COLLECTIONS_API` as `CollectionsDB`, and update `collections-db.spec.ts`.
3. Dexie schema: edit `version(1)` in place (devices start clean).
   - `collections` rows gain `version`, `cardsAfter: {rank, id} | null` and `cardsComplete: boolean`.
   - `cards` rows gain `version`.
   - Add a `meta` table, keyed by `key`.
4. The full-sync merge writes `cardsComplete = true` (it still loads every card). Behavior is the same as before.
5. Add `fake-indexeddb` as a devDependency, for the Dexie specs in 05 and 06.

## Scope Limits
- Don't change what is fetched or when (that's 05 and 06).
- Don't add `loadMoreCards` or any UI.
- Don't add helpers to `dexie-collections-db.ts`. Anything new goes in its own small file.
- Don't fix the user-switch bug here.

## Dependencies
- `fake-indexeddb` (devDependency).

## Check When Done
- [ ] `npx nx test data-access` and `npx nx lint data-access` pass.
- [ ] `npx nx build save-app-web` and `npx nx build save-app-mobile` pass.
- [ ] On web and Android, create, edit, move and delete a card, an offline edit syncs later, and an offline share lands in the inbox.
- [ ] `SaveApp-UI/README.md` and CLAUDE.md no longer mention the `'remote'` store.
