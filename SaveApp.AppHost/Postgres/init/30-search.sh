#!/usr/bin/env bash
# SearchService's role and schema. Runs after 10-collections.sh (name order), on a fresh data volume only.
# Kafka events tell it what to embed. It can't read collections.*, only reference it: its vectors are deleted with their cards.
# Needs SEARCH_SERVICE_PASSWORD (the AppHost passes its search-service-password parameter).
: "${SEARCH_SERVICE_PASSWORD:?SEARCH_SERVICE_PASSWORD is not set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
     -v svc_password="$SEARCH_SERVICE_PASSWORD" <<'SQL'
CREATE ROLE search_service LOGIN PASSWORD :'svc_password';

\connect collections
-- Its own schema: the card vectors and CAP's message tables.
CREATE SCHEMA search AUTHORIZATION search_service;

-- For the foreign key search.card_embeddings → collections.cards (ON DELETE CASCADE). REFERENCES doesn't allow reading.
GRANT USAGE ON SCHEMA collections TO search_service;
ALTER DEFAULT PRIVILEGES FOR ROLE collections_service IN SCHEMA collections GRANT REFERENCES ON TABLES TO search_service;
SQL
