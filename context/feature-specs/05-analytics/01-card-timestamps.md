# 01 – Card and collection timestamps (contract + backend + client)

## Goal
Cards and collections carry `createdAt` and `updatedAt`, so analytics can show trends ("cards added per week", "untouched for 90 days"). A card created offline, or shared from Android while signed out, keeps the time it was **created** on the device, not the time it was uploaded.

## Implementation
1. **Contract** (additive only):
   - `contracts/schemas/card.yaml`: optional `createdAt` and `updatedAt` (`string`, `format: date-time`) on `CardResponse`, and an optional `createdAt` on `CardRequest`.
   - `contracts/schemas/collection.yaml`: optional `createdAt` and `updatedAt` on `CollectionResponse` and `CollectionMetadataResponse`, and an optional `createdAt` on `CreateCollectionRequest`.
   - Run `scripts/check-breaking.sh main`.
2. **Domain**: `CreatedAt` and `UpdatedAt` (`DateTimeOffset`) on `Domain/Cards/Card.cs` and `Domain/Collections/Collection.cs`.
   - `created_at` has the DB default `now()`.
   - `updated_at` is stamped by the existing `BEFORE INSERT OR UPDATE` trigger in `Persistence/Sql/sync_versioning.sql`, so `ExecuteUpdate`, moves and raw SQL count too. Keep it idempotent (`CREATE OR REPLACE`).
   - `UpdatedAt` is read-only for EF, like `Version`.
3. **Create rule**: on create, use the client's `createdAt` when it is present and not later than the server's `now()`. Otherwise use `now()`. Updates never change `CreatedAt`.
4. **Mapping**: `Api/Mapping/CollectionMapper` and `SyncMapper` copy both fields into the responses.
5. **Migration**: regenerate the single `InitialCreate` (see CLAUDE.md, *Commands → Backend*) and reset dev DBs.
6. **Client**: `facade.createCard` and `facade.createCollection` stamp `createdAt: new Date().toISOString()` on the request. The outbox stores it, so a replay sends the original time. `ShareInboxService` goes through `createCard`, so it is covered.
   - Dexie rows keep the server shape, and the new fields are optional, so no Dexie version bump is needed.
7. **Docs**: CLAUDE.md (API notes, the trigger), `CollectionsDB/README.md` (data model), `contracts/README.md` if needed.

## Verification
- `dotnet build`, then `aspire run` on a reset volume.
- `curl` POST a card with `X-Profile: {"id":"dev","name":"dev"}`:
  - With no `createdAt`, the response has a server time.
  - With a past `createdAt`, it keeps that time.
  - With a future `createdAt`, the server time is used.
- PUT changes `updatedAt` but not `createdAt`. A move changes `updatedAt`.
- Offline on web: create a card, wait a minute, go online. After sync, `createdAt` is the time the card was made, not the upload time.
- `GET api/Sync/changes?since=0` includes the fields on collections.
