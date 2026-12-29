#!/usr/bin/env bash
# Shared Postgres: one schema + one login role per service, user-scoped read views for every other service.
# Runs once, on a fresh data volume only (docker-entrypoint-initdb.d). To apply a change, reset the volume.
# Needs COLLECTIONS_SERVICE_PASSWORD (the AppHost passes its collections-service-password parameter).
: "${COLLECTIONS_SERVICE_PASSWORD:?COLLECTIONS_SERVICE_PASSWORD is not set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
     -v svc_password="$COLLECTIONS_SERVICE_PASSWORD" <<'SQL'
-- The database Aspire's AddDatabase("collections") names; Aspire skips its CREATE when it exists.
SELECT 'CREATE DATABASE collections' WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'collections')\gexec

-- CollectionsService logs in as this role. It owns only its schemas, so it writes nowhere else.
CREATE ROLE collections_service LOGIN PASSWORD :'svc_password';
-- Group role for every reader service (their init files grant it): it may SELECT the read views and nothing else.
CREATE ROLE shared_reader NOLOGIN;

\connect collections
-- For SearchService's index. Here because only a superuser can create it.
CREATE EXTENSION IF NOT EXISTS vector SCHEMA public;

-- Tables, EF history, triggers: only CollectionsService touches these.
CREATE SCHEMA collections AUTHORIZATION collections_service;

-- Read views (CollectionsDB/src/Persistence/Sql/read_views.sql), filtered on app.user_id. Readers may SELECT them only.
CREATE SCHEMA collections_read AUTHORIZATION collections_service;
GRANT USAGE ON SCHEMA collections_read TO shared_reader;
-- Views the service creates later are readable without the service granting anything.
ALTER DEFAULT PRIVILEGES FOR ROLE collections_service IN SCHEMA collections_read GRANT SELECT ON TABLES TO shared_reader;
SQL
