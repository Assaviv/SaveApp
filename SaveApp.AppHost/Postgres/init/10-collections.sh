#!/usr/bin/env bash
# Shared Postgres: one schema + one login role per service. Services read each other's data through their APIs.
# Runs once, on a fresh data volume only (docker-entrypoint-initdb.d). To apply a change, reset the volume.
# Needs COLLECTIONS_SERVICE_PASSWORD (the AppHost passes its collections-service-password parameter).
: "${COLLECTIONS_SERVICE_PASSWORD:?COLLECTIONS_SERVICE_PASSWORD is not set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
     -v svc_password="$COLLECTIONS_SERVICE_PASSWORD" <<'SQL'
-- The database Aspire's AddDatabase("collections") names; Aspire skips its CREATE when it exists.
SELECT 'CREATE DATABASE collections' WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'collections')\gexec

-- CollectionsService logs in as this role. It owns only its schema, so it writes nowhere else.
CREATE ROLE collections_service LOGIN PASSWORD :'svc_password';

\connect collections
CREATE EXTENSION IF NOT EXISTS vector SCHEMA public;

-- Tables, EF history, triggers: only CollectionsService touches these.
CREATE SCHEMA collections AUTHORIZATION collections_service;
SQL
