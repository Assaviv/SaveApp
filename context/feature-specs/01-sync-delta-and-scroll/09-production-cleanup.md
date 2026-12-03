# 09 – Production cleanup (backend + small client change)

## Goal
Remove the leftovers of the old "whole tree" API before the feature goes to production. These are API shapes that made sense when every client had every card, plus some sync overhead and old upgrade code. After this change:
- no endpoint can delete cards it was never sent
- collections are created as metadata only
- every device shows collections in the same order
- an idle sync poll costs only the three change queries
- the API exposes no `UserId`, and the legacy inbox code is gone

## Implementation
1. **`PUT api/Collections/{id}` becomes metadata-only.** Today `UpdateCollectionAsync` treats the request's `Cards` as the full list and deletes every server card missing from it. Since cards load on open (05), a client renaming an unopened collection would send `cards: []` and wipe it.
   - `UpdateCollectionRequest` becomes `{ title, description, emoji }`: no `Id`, `UserId` or `Cards`. The ID comes from the route.
   - The repository updates only those three fields on the existing row and returns 404 when the collection doesn't exist. No upsert, no card loop.
   - The client doesn't call this endpoint yet (there is no rename UI), so there is no client change.
2. **`POST api/Collections` becomes metadata-only.**
   - Remove `Cards` from `CreateCollectionRequest` and from `ToDomain`.
   - Remove the embedding loop from `CreateCollectionAsync`. Creating stays idempotent: an existing ID is a no-op that returns 201.
   - Client: `CollectionsDB.insert` stops adding `cards: []`. Update its spec, which currently asserts the `cards: []` body.
3. **Shared collection order.** The server already orders collections by the identity column `Ordinal` (reset uses it), but no response sends it. So delta sync appends new collections at the local end, and devices can disagree on order.
   - Backend: add `long Ordinal` to `CollectionMetadataResponse` and `CollectionResponse`.
   - Client: `CollectionMetadata` gets `ordinal?: number`. In `apply-changes.ts`, set the row's `position` to the server's `ordinal` when one is sent (upsert and reset), and keep the current fallback when it isn't. Local inserts keep `nextCollectionPosition()` (max + 1). That is above every ordinal the device has seen, which matches the server, where later rows get higher ordinals. After upload, the delta replaces it with the real ordinal.
   - Remove the `shortcut: no server ordinal in the response…` comment.
4. **`EnsureInboxAsync` runs only on reset.** Today `SyncService.GetChangesAsync` calls it on every poll, an extra query per request. Every device starts with a reset (`since=0`), so the inbox exists before any delta. In `SyncService`, call it only when `since == 0`. A reset caused by `purged_before` (07) comes from a device that has synced before, so its inbox already exists.
5. **Index `tombstones.deleted_at`** so the daily purge doesn't scan the whole table. Add it in the single `InitialCreate` migration, changed in place: `dotnet ef migrations remove`, `dotnet ef migrations add InitialCreate`, re-append the raw SQL block, keep the namespace `CollectionsDB.Persistence.Migrations` and the file name `20261130100605_InitialCreate`. No new migration. Dev DBs are reset.
6. **No `UserId` in responses.** Remove it from `CollectionResponse` and `CollectionMetadataResponse`, and from the mappers. Remove `userId` from the client's `CollectionMetadata` type if it's there, and fix any spec fixtures.
7. **Delete the legacy shared-inbox code:** `InboxId.Legacy`, `ICollectionsRepository.AdoptCardsAndDeleteAsync` with its EF implementation, and the adoption step in `EnsureInboxAsync`. There is no production data and dev DBs start clean.

## Scope Limits
- Don't add optimistic concurrency or `If-Match` versions (conflicts stay last-write-wins). That's a separate feature.
- Don't change tombstone writing (one per cascaded card stays).
- Don't fix the user-switch data mixing bug. That's a separate PR.
- Don't add a rename UI.
- Don't change `GET api/Sync/changes` paging, the version triggers, or the purge job's logic (only its index).
- Don't touch the gateway or the `X-Profile` / 401 handling.

## Dependencies
- Sub-feature 08 (it changes `CollectionMetadata` and `CollectionsDB.insert`). Start from the feature branch after #44 merges.

## Check When Done
- [x] Against a throwaway Postgres, with header `X-Profile: {"id":"dev","name":"dev"}`:
  - `PUT api/Collections/{id}` with `{ title, description, emoji }` on a collection with 2 cards renames it, and both cards remain. It returns 404 for an unknown ID. A body that also has `cards` is ignored or rejected, and never deletes anything.
  - `POST api/Collections` without `cards` returns 201, and posting it again is a no-op that also returns 201.
  - `GET api/Sync/changes?since=0` and the deltas include `ordinal` and no `userId`. `GET api/Collections/{id}` has no `userId`.
  - A normal delta runs no inbox query (check the Npgsql spans in Aspire, or the EF log).
  - `\d tombstones` shows the `deleted_at` index, and the migration applies on a fresh DB.
- [x] Client: `data-access` specs pass, including one that a delta sets `position` from `ordinal`. Both apps build.
- [ ] Two browsers (Chrome + Firefox): create a collection in each, and after sync both show the same order.
- [x] grep finds no `InboxId.Legacy`, `AdoptCardsAndDeleteAsync`, `inbox000` or `no server ordinal` outside migrations.
- [x] `CollectionsDB/README.md`, `SaveApp-UI/README.md` (if it mentions order or create) and CLAUDE.md (API notes, the inbox line) are updated.
