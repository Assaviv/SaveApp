-- Read views: the only way another service (AnalyticsService, SearchService) reads this service's data. Readers never touch collections.*.
-- Runs after Migrate() on every startup (SqlScripts), so it must stay idempotent.
-- A view is a contract like the API: add columns only, at the end. A breaking change is a new *_v2 next to v1.
-- Each view returns only the rows of the user in app.user_id. A reader runs set_config('app.user_id', <sub>, true) in its
-- transaction; without it current_setting(..., true) is NULL and the view is empty, never another user's data.
-- security_barrier: a reader's own WHERE functions run after this filter, so they can't see other users' rows.
-- Readers get SELECT from the DB init script's default privileges (SaveApp.AppHost/Postgres/init), not from here.
BEGIN;
SELECT pg_advisory_xact_lock(hashtext('collections:read_views'));

-- The init script creates the schema (this role can't create schemas there); this only covers a bare dev DB.
DO $$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_namespace WHERE nspname = 'collections_read') THEN
        CREATE SCHEMA collections_read;
    END IF;
END $$;

CREATE OR REPLACE VIEW collections_read.collections_v1 WITH (security_barrier) AS
SELECT "Id" AS id, "Title" AS title, "Description" AS description, "Emoji" AS emoji, "Kind" AS kind,
       version, "Ordinal" AS ordinal, created_at, updated_at
FROM collections.collections
WHERE "UserId" = current_setting('app.user_id', true);

-- Base64 files never leave through a view (a reader that needs one calls the API): value is NULL for IMAGE and AUDIO, and
-- value_without_media drops only the data: URLs, so links, artist and album stay. The same rule as CardText.WithoutMedia.
CREATE OR REPLACE VIEW collections_read.cards_v1 WITH (security_barrier) AS
SELECT "Id" AS id, "CollectionId" AS collection_id, "Key" AS key,
       CASE WHEN "CardType" IN ('IMAGE', 'AUDIO') THEN NULL ELSE "Value" END AS value,
       "CardType" AS card_type, "IsFavorite" AS is_favorite, "IsArchived" AS is_archived, "Rank" AS rank,
       version, created_at, updated_at,
       CASE
           WHEN "CardType" = 'IMAGE' AND jsonb_typeof("Value") = 'string' AND starts_with("Value" #>> '{}', 'data:') THEN NULL
           WHEN "CardType" = 'AUDIO' AND jsonb_typeof("Value") = 'object' THEN "Value" - ARRAY(
               SELECT f.key FROM jsonb_each_text("Value") f WHERE f.key IN ('src', 'cover') AND starts_with(f.value, 'data:'))
           ELSE "Value"
       END AS value_without_media
FROM collections.cards
WHERE "UserId" = current_setting('app.user_id', true);
COMMIT;
