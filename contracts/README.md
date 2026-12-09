# contracts

The source of truth for every wire shape, as OpenAPI 3.1. Each stack uses a library generated from here and holds no wire types of its own, so a stale copy is a compile error instead of a silent mismatch. Nothing generated is committed.

| File | What |
|---|---|
| `schemas/card.yaml` | `CardType`, `CardResponse`, `CardRequest` |
| `schemas/collection.yaml` | `CollectionKind`, collection responses and create/update requests |
| `schemas/sync.yaml` | `ChangesResponse`, `DeletedResponse`, `TombstoneKind` |
| `schemas/user-profile.yaml` | `UserProfile`, the `X-Profile` header JSON (gateway → services) |
| `db/collections_read.yaml` | Columns of CollectionsService's read views (`collections_read.collections_v1`, `cards_v1`) in the shared Postgres, each `$ref`ing the wire field it carries |
| `collections-api.yaml` | CollectionsService paths. It `$ref`s `schemas/*` and lists them under `components.schemas`, so every generator names them. |

Each `schemas/*.yaml` is a complete OpenAPI document (empty `paths`), so a stack can generate from one file alone. A new service gets its own `<name>-api.yaml` that `$ref`s the same schemas. Enums travel as their **names** (strings).

| Consumer | Tool | Output |
|---|---|---|
| CollectionsDB (C#) | Project `dotnet/SaveApp.Contracts.csproj` (namespace `SaveApp.Contracts`): `NSwag.MSBuild`, DTOs only, on `dotnet build`. Referenced by `CollectionsService.csproj`. | its `obj/` |
| SaveAppGateway (Java) | Gradle project `java/` (`com.aviv.saveapp:contracts`): `org.openapi.generator` (`spring`, models only) before `compileJava`. The gateway pulls it in with `includeBuild('../contracts/java')`. | its `build/` |
| SaveApp-UI (TS) | Nx lib `libs/shared/contracts` (`@save-app/contracts`): `openapi-typescript --enum --root-types` (`npm run gen:api`), run by `postinstall` and before every Nx build, test, lint and serve | `libs/shared/contracts/src/api.generated.ts` (git-ignored) |

## Changing a schema

1. Edit the YAML.
2. Build each stack (`dotnet build`, `./gradlew build`, `npx nx build …`). Each regenerates its library, so fix the compile errors there.
3. Run `scripts/check-breaking.sh <base-ref>` (the branch the PR targets, e.g. `feat/shared-schemas`). It lints the spec (`redocly lint`, config in `redocly.yaml`), then runs [oasdiff](https://github.com/oasdiff/oasdiff) `breaking` in Docker against `contracts/` at that ref and fails on any error or warning, such as a removed or renamed field, a removed enum value or a field made required.

## Upgrade rules, one per layer

A schema change reaches five places, and each one has old data or old clients that outlive the deploy.

| Layer | How to change it | Rule |
|---|---|---|
| **API contract** (`contracts/*.yaml`) | Edit the YAML → build every stack and fix its compile errors → `check-breaking.sh <base>` | Installed APKs lag behind the server, and the client outbox replays payloads queued by an older app. So only **add** fields and make them **optional**. Never rename or remove a field an app still sends or reads, and never remove an enum value. A breaking change is a **new endpoint** next to the old one. |
| **Owned tables** (shared Postgres) | Only the owning service writes or migrates its Postgres schema, with its own tool and its own history table in that schema. CollectionsService: EF, schema `collections`, one regenerated `InitialCreate` (see CLAUDE.md for the command). A Java service: Flyway with its own schema and history table. Raw SQL EF can't express goes in `Persistence/Sql/*.sql`, which runs idempotently after `Migrate()` on every start. | Internal tables may change freely, since nobody else reads them. A new service gets its own schema and login role in `SaveApp.AppHost/Postgres/init/` (plus `GRANT shared_reader TO <role>` if it reads other services' views). |
| **Shared read views** (`collections_read.*_v1`) | The owner edits `CREATE OR REPLACE VIEW` in `Persistence/Sql/views.sql` (reapplied at startup), updates `db/collections_read.yaml`, and runs `scripts/check-db-contracts.sh` | A view is a contract like the API. Add columns only, **at the end** (Postgres refuses anything else in `CREATE OR REPLACE VIEW`). A breaking change is a new `*_v2` next to `v1`. Drop `v1` once no reader uses it. |
| **Dexie** (device IndexedDB) | `this.version(n+1).stores({...}).upgrade(tx => ...)` in `CollectionsDexie` (`SaveApp-UI/libs/data-access/src/lib/dexie-collections-db.ts`) | Bump the version only when an index or the stored row shape changes. A new optional card field needs no bump, because a card row stores the whole `CardResponse`. |
| **Outbox** (`QueuedChange` rows) | Nothing to run: queued changes stay on the device across an app update | The new app must still read and send every payload shape the old app queued, or its Dexie upgrade must rewrite those rows. |

**Now (no production):** there is no backward-compat code. Breaking changes are fine: regenerate `InitialCreate`, reset the dev databases (fresh Postgres volume) and clear IndexedDB on test devices. The rules above still say which change would be breaking.

**Once there is production:** the rules are binding. EF gets real incremental migrations instead of a regenerated `InitialCreate`, Dexie gets version bumps with `upgrade()`, and an API or view change ships as additive first, with the old shape removed only when no installed app or reader still uses it.

## DB view contracts

Other services read CollectionsService's data only through the views in `db/collections_read.yaml` (they return just the user in `SET LOCAL app.user_id`; see CollectionsDB's README). A view is a contract like the API: add columns at the end only, and make a breaking change as a new `*_v2` view. Readers map rows to the generated models of the `$ref`'d schemas.

`scripts/check-db-contracts.sh` fails when the live views' columns (name, order, Postgres type) differ from that file. It needs a running DB where the service has started, so no build runs it; run it after changing a view:

```bash
PSQL="docker exec -i <postgres container> psql -U postgres -d collections" scripts/check-db-contracts.sh
```
