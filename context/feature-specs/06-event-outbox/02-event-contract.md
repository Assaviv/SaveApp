# 02 – Event contract

## Goal
The Kafka event shape is defined once, in `contracts/`, like every other wire shape. The C# backend (NSwag), the Java gateway (openapi-generator) and the UI (openapi-typescript) all generate it, so a future consumer in any language reads the same types CollectionsService publishes (01). The contract also states **how a consumer must apply events**, since they arrive unordered and sometimes twice.

## Implementation
1. **New `contracts/schemas/events.yaml`.** A complete OpenAPI 3.1 document with empty `paths`, like `sync.yaml`:
   - `CollectionsEventType`: string enum `COLLECTION_CREATED, COLLECTION_UPDATED, COLLECTION_DELETED, CARD_CREATED, CARD_UPDATED, CARD_MOVED, CARD_DELETED`. Travels as its name.
   - `CollectionsEvent`: `required: [eventId, type, userId, version, occurredAt]`
     - `eventId`: string, `format: uuid`. Unique per event.
     - `type`: `CollectionsEventType`.
     - `userId`: string, the Keycloak `sub`. Events are internal (service to service), so they carry the user, unlike API responses.
     - `version`: int64, the user's sync version of this change (the same number `GET api/Sync/changes` returns). It increases per user, so it also increases per card and per collection.
     - `occurredAt`: `date-time`, when the change was written: the row's `updated_at`, or the tombstone's `deleted_at`.
     - `collection`: `$ref: './collection.yaml#/components/schemas/CollectionMetadataResponse'`, set for `COLLECTION_CREATED` / `COLLECTION_UPDATED`.
     - `card`: `$ref: './card.yaml#/components/schemas/CardResponse'`, set for `CARD_CREATED` / `CARD_UPDATED` / `CARD_MOVED`. It carries the **full** card after the change, with its current `collectionId`.
     - `deleted`: `$ref: './sync.yaml#/components/schemas/DeletedResponse'`, set for the two `*_DELETED` types.
     - `valueOmitted`: boolean, optional. True when the entity is incomplete: base64 `data:` URLs were removed (IMAGE value, AUDIO `src` / `cover`), a card value over 512 KB of JSON is `null`, or a text field over 16K characters was cut (01's size guard). Fetch the entity from the API.
   - Optional fields are left out when unset, never sent as `null`.
   - The `CollectionsEvent` description documents the guarantees and the **consumer rules**:
     - Topic `collections.events.v1`, key = `userId`.
     - Delivery is **at-least-once**: an event can arrive twice.
     - Events are **not ordered**, not even per user: CAP sends them in parallel, and a failed send is retried later, after newer events (01).
     - **How to apply an event (required):** keep the last applied `version` **per entity** (card id, collection id), deletes included.
       1. `version` ≤ the entity's last version → ignore it (a duplicate, or older than what you have).
       2. A `*_DELETED` event → delete the entity and keep a tombstone `(id, version)`, so a late older event can't bring it back.
       3. Otherwise apply the event's full state (upsert) and store its `version`.
       4. A card may name a `collectionId` you have not seen yet: store it anyway, with no foreign key to the collection.
       - Never keep one watermark per **user** and skip by it: a replayed event about another entity would be dropped forever.
       - A consumer may purge its tombstones after a while. Then a late event older than that window can bring an entity back, so keep them at least 90 days (how long CAP keeps a failed event for a retry).
2. **`contracts/collections-api.yaml`**: add `CollectionsEventType` and `CollectionsEvent` under `components.schemas` (`$ref: './schemas/events.yaml#/…'`), like the other shared schemas. No path uses them; listing them is what makes every generator name them. Check that `redocly.yaml` doesn't flag unused components; if it does, allow it for these two.
3. **`contracts/README.md`**:
   - Add the `schemas/events.yaml` row to the file table.
   - Add a short "Events" note: the Kafka topic and key, at-least-once, "not ordered", the four consumer rules above, and that event fields follow the same **additive and optional only** rule as the API. An old consumer must keep reading new events, and a breaking change is a new topic (`collections.events.v2`).

## Scope Limits
- Contracts only. No producer or consumer code; nothing uses the generated types until 01.
- No AsyncAPI document or schema registry (see STATUS: out of scope).
- `CardResponse`, `CollectionMetadataResponse` and `DeletedResponse` are reused as they are, with no event-only copies.

## Dependencies
- None. It can run in parallel with 01.

## Check When Done
- [x] `dotnet build Collections.slnx`: `SaveApp.Contracts` generates `CollectionsEvent` and `CollectionsEventType` (namespace `SaveApp.Contracts`).
- [x] `./gradlew build` in `SaveAppGateway/` still passes (the contracts build generates the new models).
- [x] `npx nx run contracts:generate` in `SaveApp-UI/` writes both types to `api.generated.ts`, and `npx nx lint data-access` still passes.
- [x] `scripts/check-breaking.sh feat/event-outbox` passes: the change is additive.
- [x] `contracts/README.md` updated (file table + events note with the consumer rules), and the `contracts/` row in `CLAUDE.md` mentions the event schema.
