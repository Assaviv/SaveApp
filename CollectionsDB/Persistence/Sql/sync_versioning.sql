-- Invisible to EF: per-user counter, plus triggers that stamp versions and write tombstones.
-- Runs after Migrate() on every startup (Program.cs), so it must stay idempotent; edit it here, never in a migration.
-- The counter row lock serializes one user's writes until commit, so commit order = version order.
BEGIN;
-- Two instances starting together would race on the DDL.
SELECT pg_advisory_xact_lock(hashtext('collections:sync_versioning'));

-- purged_before: highest tombstone version the purge job deleted; a client syncing from below it must reset.
CREATE TABLE IF NOT EXISTS user_versions (user_id text PRIMARY KEY, version bigint NOT NULL, purged_before bigint NOT NULL DEFAULT 0);

CREATE OR REPLACE FUNCTION next_user_version(uid text) RETURNS bigint LANGUAGE sql AS $$
    INSERT INTO user_versions (user_id, version) VALUES (uid, 1)
    ON CONFLICT (user_id) DO UPDATE SET version = user_versions.version + 1
    RETURNING version;
$$;

CREATE OR REPLACE FUNCTION stamp_version() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    NEW.version := next_user_version(NEW."UserId");
    RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION write_card_tombstone() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO tombstones ("UserId", kind, entity_id, collection_id, version)
    VALUES (OLD."UserId", 'card', OLD."Id", OLD."CollectionId", next_user_version(OLD."UserId"));
    RETURN OLD;
END $$;

CREATE OR REPLACE FUNCTION write_collection_tombstone() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO tombstones ("UserId", kind, entity_id, collection_id, version)
    VALUES (OLD."UserId", 'collection', OLD."Id", NULL, next_user_version(OLD."UserId"));
    RETURN OLD;
END $$;

CREATE OR REPLACE TRIGGER collections_version BEFORE INSERT OR UPDATE ON collections
    FOR EACH ROW EXECUTE FUNCTION stamp_version();
CREATE OR REPLACE TRIGGER cards_version BEFORE INSERT OR UPDATE ON cards
    FOR EACH ROW EXECUTE FUNCTION stamp_version();
CREATE OR REPLACE TRIGGER collections_tombstone AFTER DELETE ON collections
    FOR EACH ROW EXECUTE FUNCTION write_collection_tombstone();
CREATE OR REPLACE TRIGGER cards_tombstone AFTER DELETE ON cards
    FOR EACH ROW EXECUTE FUNCTION write_card_tombstone();
COMMIT;
