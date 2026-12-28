#!/usr/bin/env bash
# SearchService's role and schema. Runs after 10-collections.sh (name order), on a fresh data volume only.
# The service gets its data from Kafka, so it is not in shared_reader: it can't read collections.* or collections_read.*.
# Needs SEARCH_SERVICE_PASSWORD (the AppHost passes its search-service-password parameter).
: "${SEARCH_SERVICE_PASSWORD:?SEARCH_SERVICE_PASSWORD is not set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
     -v svc_password="$SEARCH_SERVICE_PASSWORD" <<'SQL'
CREATE ROLE search_service LOGIN PASSWORD :'svc_password';

\connect collections
-- Its own schema: the search index and CAP's message tables.
CREATE SCHEMA search AUTHORIZATION search_service;
SQL
