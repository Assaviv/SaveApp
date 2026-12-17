# 01 – Outbox table and triggers (backend DB)

## Goal
Every write to `collections.cards` or `collections.collections` inserts one row into `collections.outbox` **in the same transaction**. This covers inserts, updates, moves and deletes, cascades included. Each row holds the event type, the user, the entity, the per-user `version` and a payload **already in the contract shape** (`CardResponse`, `CollectionMetadataResponse` or `DeletedResponse` from 02), without base64 media and never larger than Kafka accepts. Nothing reads the table yet: the relay comes in 03.

## Implementation
1. **New file `CollectionsDB/src/Persistence/Sql/outbox.sql`.** `SqlScripts.ApplySqlScripts()` (`Persistence/SqlScripts.cs`) embeds and runs every `Persistence/Sql/*.sql` in name order after `Migrate()` on each startup, so the file must be idempotent (`CREATE … IF NOT EXISTS`, `CREATE OR REPLACE`). Use the same header as `sync_versioning.sql`: `BEGIN; SELECT pg_advisory_xact_lock(hashtext('collections:outbox')); … COMMIT;`. Every name is schema-qualified.
   - Table. It is not an EF entity: the relay reads across users, so EF's per-user query filters must not apply.
     ```sql
     CREATE TABLE IF NOT EXISTS collections.outbox (
         id            bigserial PRIMARY KEY,
         event_id      uuid        NOT NULL DEFAULT gen_random_uuid(),
         user_id       text        NOT NULL,
         type          text        NOT NULL,   -- CollectionsEventType name (02)
         entity_id     text        NOT NULL,
         version       bigint      NOT NULL,   -- the user's sync version of this change
         payload       jsonb       NOT NULL,   -- contract shape, camelCase keys (see below)
         value_omitted boolean     NOT NULL DEFAULT false,
         created_at    timestamptz NOT NULL DEFAULT now()
     );
     -- Every row is inserted once and deleted once: vacuum it often so it never bloats.
     ALTER TABLE collections.outbox SET (autovacuum_vacuum_scale_factor = 0, autovacuum_vacuum_threshold = 1000);
     ```
   - **Payload functions.** The payload is built with **explicit keys**, never `to_jsonb(NEW)`, so renaming a column or adding an internal one (such as `UserId`) never changes the event. They are plain SQL functions so 04's replay can build the same payload from the current row.
     - `collections.event_value(card_type text, value jsonb) RETURNS jsonb` (immutable):
       - `IMAGE`: a JSON string that starts with `data:` becomes JSON `null`. An http link is kept.
       - `AUDIO`: removes `src` and `cover` from the object when their value starts with `data:`.
       - Any other type: the value unchanged.
       - Then, for every type: if `octet_length(result::text) > 262144` (256 KB), the result is JSON `null`. Kafka's default message limit is about 1 MB, so no card event can be refused for its size.
     - `collections.card_payload(c collections.cards) RETURNS jsonb`: `jsonb_build_object('id', c."Id", 'collectionId', c."CollectionId", 'key', c."Key", 'value', collections.event_value(c."CardType", c."Value"), 'cardType', c."CardType", 'isFavorite', c."IsFavorite", 'isArchived', c."IsArchived", 'rank', c."Rank", 'version', c.version, 'createdAt', c.created_at, 'updatedAt', c.updated_at)`. The keys are exactly `CardResponse`'s.
     - `collections.card_value_omitted(c collections.cards) RETURNS boolean`: `collections.event_value(c."CardType", c."Value") IS DISTINCT FROM c."Value"`.
     - `collections.collection_payload(c collections.collections) RETURNS jsonb`: the `CollectionMetadataResponse` keys (`id`, `title`, `description`, `emoji`, `kind`, `version`, `ordinal`, `createdAt`, `updatedAt`).
     - `collections.deleted_payload(kind text, id text, collection_id text, version bigint) RETURNS jsonb`: the `DeletedResponse` keys, `kind` upper case (`CARD` / `COLLECTION`).
   - `collections.write_outbox(uid text, type text, entity_id text, version bigint, payload jsonb, value_omitted boolean)`: a plain `INSERT`.
   - `collections.card_outbox()`, an `AFTER INSERT OR UPDATE` trigger function on `collections.cards`:
     - The type is `CARD_CREATED` on INSERT. On UPDATE it is `CARD_MOVED` when `"CollectionId"` or `"Rank"` changed, and `CARD_UPDATED` otherwise. (PUT never changes the rank and a move never changes the content, so the two never mix.)
     - Payload `collections.card_payload(NEW)`, `value_omitted` from `collections.card_value_omitted(NEW)`, version `NEW.version` (the `BEFORE` trigger `cards_version` has already stamped it).
   - `collections.collection_outbox()`, `AFTER INSERT OR UPDATE` on `collections.collections`: `COLLECTION_CREATED` / `COLLECTION_UPDATED`, payload `collections.collection_payload(NEW)`. This also covers the inbox that `EnsureInboxAsync` creates lazily.
   - `CREATE OR REPLACE TRIGGER cards_outbox …` and `collections_outbox …`, `FOR EACH ROW`.
2. **Deletes, in `CollectionsDB/src/Persistence/Sql/sync_versioning.sql`.** Change `write_card_tombstone` and `write_collection_tombstone` to `INSERT … RETURNING version INTO v`, then `PERFORM collections.write_outbox(OLD."UserId", 'CARD_DELETED' | 'COLLECTION_DELETED', OLD."Id", v, collections.deleted_payload('CARD' | 'COLLECTION', OLD."Id", OLD."CollectionId" /* NULL for a collection */, v), false)`.
   - A delete event is built only from fixed columns, so it practically can't fail to map later (a lost delete is the worst event to lose, see 04).
   - It has the same version as its tombstone, which is what `GET api/Sync/changes` returns as `deleted[].version`.
   - A cascade (collection delete) fires the card trigger per card, so it writes one `CARD_DELETED` per card plus the `COLLECTION_DELETED`. The FK cascade alone would give the cards the **higher** versions (Postgres runs RI actions with `fire_triggers = false`, so the cascaded card triggers are queued after the collection's own AFTER trigger). So a `BEFORE DELETE` trigger `collections_delete_cards` on `collections.collections` deletes the collection's cards first: cards get the lower versions, then the collection, and the cascade finds nothing left. Tombstones follow the same order.
   - `outbox.sql` runs before `sync_versioning.sql` by name, and plpgsql resolves names at first call anyway.
3. Update the header comment of `sync_versioning.sql` to say the tombstone functions also write the delete events.
4. **Integration tests** (`CollectionsDB/tests/CollectionsService.IntegrationTests`, real Postgres, fresh user ids per test), one per rule:
   - Each write type writes the right `type`, `entity_id` and `version`. A collection delete gives N × `CARD_DELETED` with lower versions than its `COLLECTION_DELETED`.
   - A delete's version equals its tombstone's.
   - Per user, `version` strictly increases with `id`.
   - The IMAGE / AUDIO `data:` values are stripped with `value_omitted = true`, an image link is kept, and a 300 KB STORY value becomes `null` with `value_omitted = true`.
   - The payload deserializes into the generated `CardResponse` / `CollectionMetadataResponse` / `DeletedResponse` (once 02 has merged; until then, check the keys).
   - A rolled-back transaction leaves no outbox row.

No EF change, no migration. `collections_service` owns the `collections` schema, so it can create the table. `gen_random_uuid()` is built into Postgres 13+. `card_embeddings` gets no trigger.

## Scope Limits
- No relay, no Kafka. The `type` strings and payload keys must match 02.
- `TombstonePurgeService` emits no events. Purging tombstones is housekeeping, not a user change.
- Collection fields are not capped (they are short in practice). A collection row too large for Kafka goes to the dead-letter table (04).
- The table is not cleaned up here; the relay (03) deletes rows once Kafka acknowledged them. Until 03 ships, the table only grows (dev only).
- The `UserId` of a row is never trusted from anything but the source row (`NEW` / `OLD`).

## Dependencies
- None. It can run in parallel with 02 (the payload-shape test is finished once 02 has merged).

## Check When Done
- [ ] Two `aspire run` restarts in a row succeed. The scripts are idempotent, and the second run changes nothing.
- [ ] The integration tests above pass.
- [ ] In pgAdmin, after these actions in the web app, `SELECT id, user_id, type, entity_id, version, value_omitted FROM collections.outbox ORDER BY id` shows:
  - Create a collection → `COLLECTION_CREATED`.
  - Add 3 cards → 3×`CARD_CREATED`.
  - Edit a card → `CARD_UPDATED`.
  - Reorder a card and move one to another collection → 2×`CARD_MOVED`.
  - Rename the collection → `COLLECTION_UPDATED`.
  - Delete the collection → `CARD_DELETED` for each remaining card, then `COLLECTION_DELETED`.
- [ ] An uploaded image and an uploaded audio card have `value_omitted = true`, and `payload::text` contains no `data:`. An image **link** card keeps its URL and has `value_omitted = false`.
- [ ] `CLAUDE.md`: a short outbox note (the triggers and payload functions in `outbox.sql`, deletes in the tombstone functions, "a new user-owned table gets outbox triggers too") next to the existing note on the version/tombstone triggers, which are invisible to EF.
- [ ] `CollectionsDB/README.md`: the `outbox` table in the data model section.
