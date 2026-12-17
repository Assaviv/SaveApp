#!/usr/bin/env bash
# AnalyticsService's role and schema. Runs after 10-collections.sh (name order), on a fresh data volume only.
# The service reads CollectionsService data through the collections_read views only (shared_reader), never collections.*.
# Needs ANALYTICS_SERVICE_PASSWORD (the AppHost passes its analytics-service-password parameter).
: "${ANALYTICS_SERVICE_PASSWORD:?ANALYTICS_SERVICE_PASSWORD is not set}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
     -v svc_password="$ANALYTICS_SERVICE_PASSWORD" <<'SQL'
CREATE ROLE analytics_service LOGIN PASSWORD :'svc_password' IN ROLE shared_reader;

\connect collections
-- Its own schema, for its own tables (e.g. 03's metrics). Empty for now.
CREATE SCHEMA analytics AUTHORIZATION analytics_service;
SQL
