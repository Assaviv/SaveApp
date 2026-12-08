-- Read views: the only way another service reads this service's data (contract: contracts/db/collections_read.yaml).
-- Runs after sync_versioning.sql (files run in name order) on every startup, so it must stay idempotent.
-- A view is a contract like the API: add columns only, at the end. A breaking change is a new cards_v2 next to v1.
-- Each view returns only the rows of the user in app.user_id. A reader runs SET LOCAL app.user_id = '<sub>' in its
-- transaction; without it current_setting(..., true) is NULL and the view is empty, never another user's data.
-- security_barrier: a reader's own WHERE functions run after this filter, so they can't see other users' rows.
-- Readers get SELECT from the DB init script's default privileges (SaveApp.AppHost/Postgres/init), not from here.
BEGIN;
SELECT pg_advisory_xact_lock(hashtext('collections:views'));

-- The init script creates the schema (this role can't create schemas there); this only covers a bare dev DB.
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_namespace WHERE nspname = 'collections_read') THEN
        CREATE SCHEMA collections_read;
    END IF;
END $$;

CREATE OR REPLACE VIEW collections_read.collections_v1 WITH (security_barrier) AS
SELECT "Id" AS id, "Title" AS title, "Description" AS description, "Emoji" AS emoji, "Kind" AS kind,
       version, "Ordinal" AS ordinal
FROM collections.collections
WHERE "UserId" = current_setting('app.user_id', true);

CREATE OR REPLACE VIEW collections_read.cards_v1 WITH (security_barrier) AS
SELECT "Id" AS id, "CollectionId" AS collection_id, "Key" AS key, "Value" AS value, "CardType" AS card_type,
       "IsFavorite" AS is_favorite, "IsArchived" AS is_archived, "Rank" AS rank, version
FROM collections.cards
WHERE "UserId" = current_setting('app.user_id', true);
COMMIT;
