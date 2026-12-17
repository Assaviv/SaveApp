# AnalyticsService

The backend of the Analytics panel: `GET api/Analytics/overview?collectionId=` computes the automatic insights (totals, card mix, weekly activity, active/stale collections, checklists, detected fields) for all of a user's collections or for one. It is its own process; the gateway routes `/api/Analytics/**` here and every other `/api/**` to CollectionsService.

It owns no card data. It reads CollectionsService's data through that service's **user-scoped read views** (`collections_read.cards_v1`, `collections_read.collections_v1`), never its tables, and writes nothing.

## Architecture

```mermaid
flowchart LR
    GW["SaveAppGateway<br/>/api/Analytics/**"] -->|"X-Profile: {id, name}"| C["AnalyticsController"]
    C --> S["AnalyticsService<br/>shapes insights, detects fields (WordGroups)"]
    S --> R["NpgsqlAnalyticsRepository<br/>one REPEATABLE READ, READ ONLY snapshot"]
    R -->|"set_config('app.user_id', sub, true)<br/>SELECT … FROM collections_read.*_v1"| PG[("Postgres<br/>role analytics_service")]
    CS["CollectionsService"] -.->|"creates the views<br/>(Persistence/Sql/read_views.sql)"| PG
```

| Layer | What |
|---|---|
| `Api/AnalyticsController` | `GET api/Analytics/overview`. 401 without a valid `X-Profile`, 404 for a collection that isn't the user's. |
| `CurrentUser` | From the shared [SaveApp.Users](../SaveApp.Users/README.md): reads the gateway's `X-Profile`; no user → 401 (`UseUnauthorizedAs401`). |
| `Application/AnalyticsService` | Turns the raw rows into `AnalyticsOverviewResponse`: ranking, Monday weeks in UTC (last 12), field classification (NUMERIC / CATEGORICAL / OTHER), histogram bins, the top 10 fields. Thresholds are constants here. |
| `Application/WordGroups` | Rare keys sharing whole first or last words with number values (`Grades in …`, `… grade`) become one NUMERIC field. |
| `Persistence/NpgsqlAnalyticsRepository` | Plain Npgsql (no EF: no entities, no migrations). Every read of a request runs in one read-only `REPEATABLE READ` transaction that first sets `app.user_id`; the views keep only that user's rows, so no query filters on the user. Archived cards count only in `totals.archived`. |

Wire types come from `contracts/` (`schemas/analytics.yaml`, generated into `SaveApp.Contracts`); the path is in `collections-api.yaml`, the public API behind the gateway.

## Data access rules

- **Views only.** The `analytics_service` role (in group `shared_reader`) can `SELECT` the `collections_read` views and has no access to schema `collections`. `tests/…/ReadAccessTests` checks this.
- **Per user.** A view returns only the rows of `current_setting('app.user_id', true)`, and nothing when it isn't set. `security_barrier` keeps the reader's own `WHERE` from seeing other users' rows.
- **No media.** `cards_v1.value` is `NULL` for IMAGE and AUDIO cards, so no base64 file ever reaches this service.
- **Views are a contract.** CollectionsService may add columns at the end of a view; anything breaking ships a `*_v2` next to `v1`.
- The `analytics` schema (owned by `analytics_service`) is reserved for this service's own tables (e.g. metrics); it is empty today.

## Run

Under Aspire (`aspire run` from the repo root) it starts as `analytics-service` on port 5057 after `collections-service`, with `AnalyticsDB__ConnectionString` for the `analytics_service` role. Standalone:

```bash
cd AnalyticsService/src
AnalyticsDB__ConnectionString="Host=localhost;Port=5432;Database=collections;Username=analytics_service;Password=…" dotnet run
curl -H 'X-Profile: {"id":"dev","name":"dev"}' http://localhost:5057/api/Analytics/overview
```

The role, its password and the views exist only in a database set up by the AppHost's init scripts (`SaveApp.AppHost/Postgres/init/`, fresh volume) and a CollectionsService that has started once.

## Tests

```bash
dotnet test AnalyticsService/tests/AnalyticsService.Tests              # unit, no Docker
dotnet test AnalyticsService/tests/AnalyticsService.IntegrationTests   # Docker + postgres-vector:latest
```

- **Unit** (`AnalyticsServiceTests`): the repository is substituted; weeks, rankings, field detection and word groups.
- **Integration**: Testcontainers runs one Postgres with the AppHost's real init scripts, then CollectionsService's migrations and SQL (triggers, read views) as `collections_service`. Cards are seeded through CollectionsService's `CollectionsDBContext` (as it stores them); the real `Program.cs` runs in memory as `analytics_service`. `AnalyticsTests` covers the spec's acceptance criteria (checklist 2/5, `Score` numeric with 1 non-number, scopes, archived cards, offline `createdAt`, tenant isolation); `ReadAccessTests` covers the role and view rules.
