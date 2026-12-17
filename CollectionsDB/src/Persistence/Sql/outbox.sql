-- Invisible to EF: the event outbox. Every write to cards / collections inserts one row here in the same transaction;
-- deletes are written by the tombstone functions in sync_versioning.sql. The relay (03) reads and deletes the rows.
-- Payloads are built with explicit keys in the contract shapes (CardResponse, CollectionMetadataResponse,
-- DeletedResponse), never to_jsonb(row), so a column rename or a new internal column never changes an event.
-- Runs after Migrate() on every startup, so it must stay idempotent. Every name is schema-qualified.
BEGIN;
SELECT pg_advisory_xact_lock(hashtext('collections:outbox'));

-- Not an EF entity: the relay reads across users, so EF's per-user query filters must not apply.
CREATE TABLE IF NOT EXISTS collections.outbox (
    id            bigserial PRIMARY KEY,
    event_id      uuid        NOT NULL DEFAULT gen_random_uuid(),
    user_id       text        NOT NULL,
    type          text        NOT NULL,   -- CollectionsEventType name (02)
    entity_id     text        NOT NULL,
    version       bigint      NOT NULL,   -- the user's sync version of this change
    payload       jsonb       NOT NULL,   -- contract shape, camelCase keys
    value_omitted boolean     NOT NULL DEFAULT false,
    created_at    timestamptz NOT NULL DEFAULT now()
);
-- Every row is inserted once and deleted once: vacuum it often so it never bloats.
ALTER TABLE collections.outbox SET (autovacuum_vacuum_scale_factor = 0, autovacuum_vacuum_threshold = 1000);

-- A card value for an event: no base64 media (data: URLs), and never over 256 KB (Kafka's default limit is ~1 MB).
CREATE OR REPLACE FUNCTION collections.event_value(card_type text, value jsonb) RETURNS jsonb
LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN octet_length(v::text) > 262144 THEN NULL ELSE v END
    FROM (SELECT CASE
        WHEN card_type = 'IMAGE' AND jsonb_typeof(value) = 'string' AND value #>> '{}' LIKE 'data:%' THEN NULL
        WHEN card_type = 'AUDIO' AND jsonb_typeof(value) = 'object'
            THEN value - ARRAY(SELECT k FROM unnest(ARRAY['src', 'cover']) k WHERE value ->> k LIKE 'data:%')
        ELSE value
    END AS v) stripped;
$$;

-- Keys are exactly CardResponse's.
CREATE OR REPLACE FUNCTION collections.card_payload(c collections.cards) RETURNS jsonb LANGUAGE sql STABLE AS $$
    SELECT jsonb_build_object(
        'id', c."Id", 'collectionId', c."CollectionId", 'key', c."Key",
        'value', collections.event_value(c."CardType", c."Value"), 'cardType', c."CardType",
        'isFavorite', c."IsFavorite", 'isArchived', c."IsArchived", 'rank', c."Rank", 'version', c.version,
        'createdAt', c.created_at, 'updatedAt', c.updated_at);
$$;

CREATE OR REPLACE FUNCTION collections.card_value_omitted(c collections.cards) RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT collections.event_value(c."CardType", c."Value") IS DISTINCT FROM c."Value";
$$;

-- Keys are exactly CollectionMetadataResponse's.
CREATE OR REPLACE FUNCTION collections.collection_payload(c collections.collections) RETURNS jsonb LANGUAGE sql STABLE AS $$
    SELECT jsonb_build_object(
        'id', c."Id", 'title', c."Title", 'description', c."Description", 'emoji', c."Emoji", 'kind', c."Kind",
        'version', c.version, 'ordinal', c."Ordinal", 'createdAt', c.created_at, 'updatedAt', c.updated_at);
$$;

-- Keys are exactly DeletedResponse's; kind is upper case (CARD / COLLECTION), collection_id NULL for a collection.
CREATE OR REPLACE FUNCTION collections.deleted_payload(kind text, id text, collection_id text, version bigint)
RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
    SELECT jsonb_build_object('kind', upper(kind), 'id', id, 'collectionId', collection_id, 'version', version);
$$;

CREATE OR REPLACE FUNCTION collections.write_outbox(
    uid text, type text, entity_id text, version bigint, payload jsonb, value_omitted boolean) RETURNS void
LANGUAGE sql AS $$
    INSERT INTO collections.outbox (user_id, type, entity_id, version, payload, value_omitted)
    VALUES (uid, type, entity_id, version, payload, value_omitted);
$$;

-- PUT never changes the rank and a move never changes the content, so MOVED and UPDATED never mix.
CREATE OR REPLACE FUNCTION collections.card_outbox() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    PERFORM collections.write_outbox(NEW."UserId",
        CASE
            WHEN TG_OP = 'INSERT' THEN 'CARD_CREATED'
            WHEN NEW."CollectionId" IS DISTINCT FROM OLD."CollectionId" OR NEW."Rank" IS DISTINCT FROM OLD."Rank" THEN 'CARD_MOVED'
            ELSE 'CARD_UPDATED'
        END,
        NEW."Id", NEW.version, collections.card_payload(NEW), collections.card_value_omitted(NEW));
    RETURN NULL;
END $$;

CREATE OR REPLACE FUNCTION collections.collection_outbox() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    PERFORM collections.write_outbox(NEW."UserId",
        CASE WHEN TG_OP = 'INSERT' THEN 'COLLECTION_CREATED' ELSE 'COLLECTION_UPDATED' END,
        NEW."Id", NEW.version, collections.collection_payload(NEW), false);
    RETURN NULL;
END $$;

CREATE OR REPLACE TRIGGER cards_outbox AFTER INSERT OR UPDATE ON collections.cards
    FOR EACH ROW EXECUTE FUNCTION collections.card_outbox();
CREATE OR REPLACE TRIGGER collections_outbox AFTER INSERT OR UPDATE ON collections.collections
    FOR EACH ROW EXECUTE FUNCTION collections.collection_outbox();
COMMIT;
