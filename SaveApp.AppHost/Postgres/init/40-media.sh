#!/usr/bin/env bash
# MediaService's role and schema. Runs after 10-collections.sh (name order), on a fresh data volume only.
# Its cleanup of unused files will read the cards through the collections_read views only (shared_reader), never collections.*.
# Needs MEDIA_SERVICE_PASSWORD (the AppHost passes its media-service-password parameter).
: "${MEDIA_SERVICE_PASSWORD:?MEDIA_SERVICE_PASSWORD is not set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
     -v svc_password="$MEDIA_SERVICE_PASSWORD" <<'SQL'
CREATE ROLE media_service LOGIN PASSWORD :'svc_password' IN ROLE shared_reader;

\connect collections
-- Its own schema: the record of each uploaded file.
CREATE SCHEMA media AUTHORIZATION media_service;
SQL
