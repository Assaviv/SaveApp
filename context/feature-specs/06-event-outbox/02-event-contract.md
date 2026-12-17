# 02 – Event contract

## Goal
The Kafka event shape is defined once, in `contracts/`, like every other wire shape. The C# backend (NSwag), the Java gateway (openapi-generator) and the UI (openapi-typescript) all generate it, so a future consumer in any language reads the same types the relay writes. The contract also states **how a consumer must apply events**, so that a dead-lettered and replayed event (04) can never corrupt a consumer.

## Implementation
1. **New `contracts/schemas/events.yaml`.** A complete OpenAPI 3.1 document with empty `paths`, like `sync.yaml`:
   - `CollectionsEventType`: string enum `COLLECTION_CREATED, COLLECTION_UPDATED, COLLECTION_DELETED, CARD_CREATED, CARD_UPDATED, CARD_MOVED, CARD_DELETED`. The names must match the `type` strings the triggers write (01).
   - `CollectionsEvent`: `required: [eventId, type, userId, version, occurredAt]`
     - `eventId`: string, `format: uuid`. Unique per event.
     - `type`: `CollectionsEventType`.
     - `userId`: string, the Keycloak `sub`. Events are internal (service to service), so they carry the user, unlike API responses.
     - `version`: int64, the user's sync version of this change (the same number `GET api/Sync/changes` returns). It increases per user, so it also increases per card and per collection.
     - `occurredAt`: `date-time`, the `created_at` of the outbox row.
     - `collection`: `$ref: './collection.yaml#/components/schemas/CollectionMetadataResponse'`, set for `COLLECTION_CREATED` / `COLLECTION_UPDATED`.
     - `card`: `$ref: './card.yaml#/components/schemas/CardResponse'`, set for `CARD_CREATED` / `CARD_UPDATED` / `CARD_MOVED`. It carries the **full** card after the change, with its current `collectionId`.
     - `deleted`: `$ref: './sync.yaml#/components/schemas/DeletedResponse'`, set for the two `*_DELETED` types.
     - `valueOmitted`: boolean, optional. True when `card.value` is incomplete: base64 `data:` URLs were removed (IMAGE value, AUDIO `src` / `cover`), or the value was over 256 KB and is `null`. Fetch the card from the API for the full value.
   - The `CollectionsEvent` description documents the guarantees and the **consumer rules**:
     - Topic `collections.events.v1`, key = `userId`.
     - Delivery is **at-least-once**: an event can arrive twice.
     - Events of a user **usually** arrive in `version` order, but **not always**: an event that failed to publish is parked and replayed later (04), after newer events of the same user.
     - **How to apply an event (required):** keep the last applied `version` **per entity** (card id, collection id), deletes included.
       1. `version` ≤ the entity's last version → ignore it (a duplicate, or older than what you have).
       2. A `*_DELETED` event → delete the entity and keep a tombstone `(id, version)`, so a late older event can't bring it back.
       3. Otherwise apply the event's full state (upsert) and store its `version`.
       4. A card may name a `collectionId` you have not seen yet: store it anyway, with no foreign key to the collection.
       - Never keep one watermark per **user** and skip by it: a replayed event about another entity would be dropped forever.
       - A consumer may purge its tombstones after a while. Then a replay older than that window can bring an entity back, so keep them at least as long as the dead-letter table can hold rows (forever by default).
2. **`contracts/collections-api.yaml`**: add `CollectionsEventType` and `CollectionsEvent` under `components.schemas` (`$ref: './schemas/events.yaml#/…'`), like the other shared schemas. No path uses them; listing them is what makes every generator name them. Check that `redocly.yaml` doesn't flag unused components; if it does, allow it for these two.
3. **`contracts/README.md`**:
   - Add the `schemas/events.yaml` row to the file table.
   - Add a short "Events" note: the Kafka topic and key, at-least-once, "usually ordered", the four consumer rules above, and that event fields follow the same **additive and optional only** rule as the API. An old consumer must keep reading new events, and a breaking change is a new topic (`collections.events.v2`).

## Scope Limits
- Contracts only. No producer or consumer code; nothing uses the generated types until 03.
- No AsyncAPI document or schema registry (see STATUS: out of scope).
- `CardResponse`, `CollectionMetadataResponse` and `DeletedResponse` are reused as they are, with no event-only copies.

## Dependencies
- None. It can run in parallel with 01.

## Check When Done
- [ ] `dotnet build Collections.slnx`: `SaveApp.Contracts` generates `CollectionsEvent` and `CollectionsEventType` (namespace `SaveApp.Contracts`).
- [ ] `./gradlew build` in `SaveAppGateway/` still passes (the contracts build generates the new models).
- [ ] `npx nx run contracts:generate` in `SaveApp-UI/` writes both types to `api.generated.ts`, and `npx nx lint data-access` still passes.
- [ ] `scripts/check-breaking.sh feat/event-outbox` passes: the change is additive.
- [ ] `contracts/README.md` updated (file table + events note with the consumer rules), and the `contracts/` row in `CLAUDE.md` mentions the event schema.
