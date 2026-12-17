-- Invisible to EF: per-user counter, plus triggers that stamp versions (and updated_at) and write tombstones.
-- The tombstone functions also write the delete events to collections.outbox (outbox.sql), with the tombstone's version.
-- Runs after Migrate() on every startup (Program.cs), so it must stay idempotent; edit it here, never in a migration.
-- The counter row lock serializes one user's writes until commit, so commit order = version order.
-- Every name is schema-qualified, so the triggers work whatever the caller's search_path is.
BEGIN;
-- Two instances starting together would race on the DDL.
SELECT pg_advisory_xact_lock(hashtext('collections:sync_versioning'));

-- purged_before: highest tombstone version the purge job deleted; a client syncing from below it must reset.
CREATE TABLE IF NOT EXISTS collections.user_versions (user_id text PRIMARY KEY, version bigint NOT NULL, purged_before bigint NOT NULL DEFAULT 0);

CREATE OR REPLACE FUNCTION collections.next_user_version(uid text) RETURNS bigint LANGUAGE sql AS $$
    INSERT INTO collections.user_versions (user_id, version) VALUES (uid, 1)
    ON CONFLICT (user_id) DO UPDATE SET version = collections.user_versions.version + 1
    RETURNING version;
$$;

CREATE OR REPLACE FUNCTION collections.stamp_version() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    NEW.version := collections.next_user_version(NEW."UserId");
    NEW.updated_at := now();
    RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION collections.write_card_tombstone() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE v bigint;
BEGIN
    INSERT INTO collections.tombstones ("UserId", kind, entity_id, collection_id, version)
    VALUES (OLD."UserId", 'card', OLD."Id", OLD."CollectionId", collections.next_user_version(OLD."UserId"))
    RETURNING version INTO v;
    PERFORM collections.write_outbox(OLD."UserId", 'CARD_DELETED', OLD."Id", v,
        collections.deleted_payload('CARD', OLD."Id", OLD."CollectionId", v), false);
    RETURN OLD;
END $$;

CREATE OR REPLACE FUNCTION collections.write_collection_tombstone() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE v bigint;
BEGIN
    INSERT INTO collections.tombstones ("UserId", kind, entity_id, collection_id, version)
    VALUES (OLD."UserId", 'collection', OLD."Id", NULL, collections.next_user_version(OLD."UserId"))
    RETURNING version INTO v;
    PERFORM collections.write_outbox(OLD."UserId", 'COLLECTION_DELETED', OLD."Id", v,
        collections.deleted_payload('COLLECTION', OLD."Id", NULL, v), false);
    RETURN OLD;
END $$;

-- Deletes a collection's cards before the collection itself, so their tombstones and CARD_DELETED events get lower
-- versions than the collection's. The FK cascade alone would queue the card triggers after the collection's
-- (RI actions run with fire_triggers = false), giving the cards the higher versions. The cascade then finds nothing.
CREATE OR REPLACE FUNCTION collections.delete_collection_cards() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    DELETE FROM collections.cards WHERE "CollectionId" = OLD."Id";
    RETURN OLD;
END $$;

CREATE OR REPLACE TRIGGER collections_version BEFORE INSERT OR UPDATE ON collections.collections
    FOR EACH ROW EXECUTE FUNCTION collections.stamp_version();
CREATE OR REPLACE TRIGGER cards_version BEFORE INSERT OR UPDATE ON collections.cards
    FOR EACH ROW EXECUTE FUNCTION collections.stamp_version();
CREATE OR REPLACE TRIGGER collections_delete_cards BEFORE DELETE ON collections.collections
    FOR EACH ROW EXECUTE FUNCTION collections.delete_collection_cards();
CREATE OR REPLACE TRIGGER collections_tombstone AFTER DELETE ON collections.collections
    FOR EACH ROW EXECUTE FUNCTION collections.write_collection_tombstone();
CREATE OR REPLACE TRIGGER cards_tombstone AFTER DELETE ON collections.cards
    FOR EACH ROW EXECUTE FUNCTION collections.write_card_tombstone();
COMMIT;
