#!/usr/bin/env bash
# SearchService's role and schema. Runs after 10-collections.sh (name order), on a fresh data volume only.
# Kafka events tell it what to index; it reads the cards through the collections_read views only (shared_reader), never collections.*.
# Needs SEARCH_SERVICE_PASSWORD (the AppHost passes its search-service-password parameter).
: "${SEARCH_SERVICE_PASSWORD:?SEARCH_SERVICE_PASSWORD is not set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
     -v svc_password="$SEARCH_SERVICE_PASSWORD" <<'SQL'
CREATE ROLE search_service LOGIN PASSWORD :'svc_password' IN ROLE shared_reader;

\connect collections
-- Its own schema: the card vectors.
CREATE SCHEMA search AUTHORIZATION search_service;
SQL
