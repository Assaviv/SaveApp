# Plan: one language-neutral source of truth for schemas, and easy upgrades

## Context

Every wire shape is written by hand in each language that uses it, and the copies are kept in step by hand. There will be more backends, and not only .NET (Java too), so the source of truth cannot be any one language's code.

Hand-written copies as of `4340899`:

| Shape | Copies |
|---|---|
| Card | TS `Card` (`libs/shared/models/src/lib/card.model.ts`), `ChangedCard` (`collections-db.ts`); C# Domain `Card`, `CardRequest`, `CardResponse` |
| Card type enum | TS `CardType`, C# `CardType`, C# `CardTypeContract`. They are sent **as numbers**, so all three must keep the same order (`CollectionMapper` casts by number). |
| Collection | TS `Collection`, `CollectionMetadata`; C# Domain `Collection`, `Create/UpdateCollectionRequest`, `CollectionResponse`, `CollectionMetadataResponse` |
| Sync | TS `ChangesResponse` / `DeletedRow` (`collections-db.ts`); C# `ChangesResponse` / `DeletedResponse` |
| Suggest | TS `SuggestContext` (`card-suggest.service.ts`); C# `SuggestRequest`, `SuggestCollectionContext`, `SuggestExample`, `SuggestResponse` |
| `X-Profile` header (crosses Java → C#) | Java `UserProfile` (`ProfileHeaderFilter.java`); C# `HeaderProfile` (`CurrentUser.cs`) |
| Collection kind / tombstone kind | Plain strings (`"INBOX"`, `"card"`), with no shared definition |

Problem found in the new code: the version and tombstone triggers, the `user_versions` table and their functions are raw SQL at the end of `20261130100605_InitialCreate.cs`. The repo's rule is to regenerate `InitialCreate` on every schema change, and each regeneration silently deletes that SQL. Until someone notices, sync breaks: no versions are stamped and no tombstones are written.

## Part A: keep the raw SQL safe when `InitialCreate` is regenerated (do this first, it stands alone)

Move the SQL out of the migration, so regenerating the migration can't touch it:

1. Create `CollectionsDB/Persistence/Sql/sync_versioning.sql`, an embedded resource (`<EmbeddedResource Include="Persistence/Sql/*.sql" />`). Use the same SQL, rewritten so it can run more than once:
   - `CREATE TABLE IF NOT EXISTS user_versions …`
   - `CREATE OR REPLACE FUNCTION …` for all four functions
   - `CREATE OR REPLACE TRIGGER …` for all four triggers (needs Postgres 14 or newer; the image is `postgres:19rc1`)
   - All of it in one transaction that starts with `SELECT pg_advisory_xact_lock(…)`, so two service instances starting at once don't race on the DDL.
2. In `Program.cs`, right after `db.Database.Migrate()`, read the resource and run it with `db.Database.ExecuteSqlRaw(sql)`. Every startup then re-applies it, and editing the file is how you change a trigger. No migration is involved.
3. Remove both `migrationBuilder.Sql(...)` blocks from `InitialCreate` (the Up block and the Down block). Update the comment in `CollectionsDBContext.cs:134` to point at the `.sql` file.
4. Update CLAUDE.md and the CollectionsDB README: the "re-append its raw SQL block" step and that gotcha go away. The new rule is that raw SQL lives in `Persistence/Sql/` and runs after `Migrate()`.

This keeps the "one squashed `InitialCreate`" rule from the no-backward-compat memory. Once there is production, the same file keeps working next to normal migrations.

## Part B: contract-first OpenAPI in a neutral `contracts/` folder

**Why this approach:** with several backend languages, the only shared format every stack can generate code from is OpenAPI 3.1 (JSON Schema). Each stack generates its own models at build time with its usual tool. Then a contract change means editing one YAML file, and a stale copy becomes a compile error.

```
contracts/
  schemas/            # shared building blocks, $ref'd by every API
    card.yaml         # Card, CardType (string enum), CardValue later
    collection.yaml   # CollectionMetadata, CollectionKind
    sync.yaml         # ChangesResponse, Deleted (kind: card | collection)
    user-profile.yaml # X-Profile header payload (gateway → services)
  collections-api.yaml  # paths of CollectionsService; $refs schemas/*
  README.md           # how to change a schema, upgrade rules (Part C)
```

New backend services get their own `<name>-api.yaml`, which references the same `schemas/`.

### Generation, one usual tool per stack

| Consumer | Tool | Where the output goes |
|---|---|---|
| CollectionsService (C#) | `NSwag.MSBuild`, DTOs only (`generateClientClasses: false`, `generateDtoTypes: true`), run on `dotnet build` | `obj/`, not committed. Namespace `CollectionsDB.Api.Contracts`. |
| Gateway and future Java services | Gradle plugin `org.openapi.generator`, `globalProperties = [models: '']`, wired before `compileJava` | `build/generated/`, not committed |
| SaveApp-UI (TS) | `openapi-typescript --enum` (types only, no runtime code), npm script `gen:api` | `libs/shared/models/src/lib/api.generated.ts`, **committed**. Nx has no build hook into the shared models alias, so a committed file plus a drift check is simpler than a generate step on every target. |

### Moving the existing code onto it (one PR per step, each step leaves a working app)

1. **Write the spec from what exists now.** Swashbuckle's current output is a starting point: `dotnet swagger tofile`, then split it into `contracts/` by hand. Change two things while doing it:
   - Enums are strings (`CardType`, `CollectionKind`, `Deleted.kind`), which removes the "same order" rule.
   - `POST api/RAG/search` declares its body as `type: string`.
2. **C#:** replace the hand-written `Api/Contracts/**` records with the generated ones, and add `JsonStringEnumConverter`. In `CollectionMapper`, map the enum by name (`Enum.Parse`) instead of casting by number; delete `CardTypeContract`. Keep the Domain classes: they are EF entities, not wire types. Remove Swashbuckle's generator and serve `contracts/collections-api.yaml` to Swagger UI, so the docs are the spec itself.
3. **Java gateway:** generate `UserProfile` from `user-profile.yaml` and replace the private record in `ProfileHeaderFilter`. On the C# side, `CurrentUser` uses the generated class as well.
4. **TS:** `card.model.ts` / `collection.model.ts` / `database.types.ts` become aliases built from `api.generated.ts`. For example, `Card` = `CardResponse` without `collectionId` and `version`, and `CardType` re-exports the generated enum (registry lookups like `cardToComponentMap[CardType.STORY]` keep working). `collections-db.ts` and `card-suggest.service.ts` delete their own `ChangesResponse`, `DeletedRow` and `SuggestContext` and use the generated ones.
5. **One command plus a drift check:** `scripts/gen-schemas.sh` lints the spec (`redocly lint`, run through npx), runs `gen:api` and builds C# and Java. In CI, or as a pre-push hook while there is no CI: `gen-schemas.sh && git diff --exit-code`.

The Dexie row types (`CollectionRow`, `CardRow`, `QueuedChange`) stay in TS. They describe local storage, not wire shapes, but they are built from the generated types, so a new field reaches them automatically.

## Part C: how to roll out a schema change, one rule per layer (goes in `contracts/README.md` + CLAUDE.md)

| Layer | How to upgrade | Rule |
|---|---|---|
| API contract | Edit `contracts/*.yaml` → `gen-schemas.sh` → fix the compile errors in every stack | APKs lag behind the server, and the outbox replays old payloads. So only add fields, and make them optional. Never rename or remove a field the app still sends. A breaking change gets a new endpoint. CI enforces this with `oasdiff breaking origin/main contracts/collections-api.yaml` (Docker image, nothing to install). |
| Owned tables (shared Postgres) | Only the owning service changes its tables, with its own tool: EF for .NET (one regenerated `InitialCreate` until production), Flyway for Java. Each service keeps its tables, migration history and raw SQL in its own Postgres schema (Part D). | Only the owner ever writes or migrates a table. Its internal tables may change freely. |
| Shared read views | The owner edits `CREATE OR REPLACE VIEW` in its `Persistence/Sql/*.sql` (Part A), which reapplies it at startup | A view is a contract, like the API. Add columns only, at the end (Postgres refuses anything else in `CREATE OR REPLACE VIEW`). To make a breaking change, add `cards_v2` next to `cards_v1` and drop `v1` once no reader uses it. |
| Dexie (device) | `version(n+1).stores({...}).upgrade(tx => …)` in `CollectionsDexie` | Bump the version only when indexes or the stored shape change. A new optional card field needs no bump, because rows store the whole `Card`. |
| Outbox | Queued `QueuedChange` rows outlive an app update | A new app version must still read the payload shapes the old version queued, or its Dexie upgrade must rewrite them. |

## Part D: one Postgres shared by all services (each service writes its own tables, all of them read)

The risk: once a Java service reads `cards` directly, every EF change to `cards` can break it without anyone noticing. Worse, the per-user filtering is an EF global query filter, so a reader that queries the table directly sees **every user's data**. The plan keeps the write side separate and turns the read side into an explicit, user-scoped contract:

1. **One Postgres schema and one DB role per service.** CollectionsService moves its tables from `public` to a `collections` schema:
   - EF: `modelBuilder.HasDefaultSchema("collections")` plus `MigrationsHistoryTable("__EFMigrationsHistory", "collections")`, then regenerate `InitialCreate` (allowed, since there's no production yet).
   - Java services: Flyway with `schemas=<service>` and their own history table.
   - Each role may write only to its own schema, enforced with `GRANT`s. The roles and grants come from a DB init script in the AppHost, next to the `postgres-vector` image. The services never grant themselves.
   - Two migration tools then never touch the same objects.
2. **Readers use views, never tables.** The owner publishes read views in a `<service>_read` schema, for example `collections_read.cards_v1` and `collections_read.collections_v1`. They are defined in the same idempotent startup SQL as Part A. Other roles get `SELECT` on `collections_read` only.
3. **Views filter by user themselves, so a forgotten filter returns nothing:**
   - Every view has `WHERE "UserId" = current_setting('app.user_id', true)`.
   - A reader runs `SET LOCAL app.user_id = '<sub from X-Profile>'` in its transaction. If it forgets, it gets zero rows, never another user's data.
   - System jobs that need every user (purges) read their own tables, not views.
4. **The view shapes join the contracts:**
   - Each view's columns are described in `contracts/db/collections_read.yaml`, as JSON Schema `$ref`s to `contracts/schemas/*`.
   - A CI test in the owner's repo compares the live view's columns (`information_schema.columns`) with that file.
   - Readers map rows to the generated types from Part B, so a Java reader of cards uses the same `Card` model it would get over HTTP.
5. **Startup order:** in the AppHost, readers `WaitFor(collections-service)`, so the views exist before a reader queries them. Each service's startup SQL takes its own advisory-lock key, so they don't block each other. `CREATE EXTENSION IF NOT EXISTS vector` runs in the DB init script, not in any one service.

Not in the plan: a shared migration tool across all services. One owner per table makes it unnecessary.

**One-time cost:** moving enums from numbers to strings changes what Dexie stores. There is no production data, so clear the local DB on test devices and write no upgrade code (no-backward-compat memory).

## Deliberately left out

- **Per-type schemas for `Card.Value`** (`jsonb`/`unknown` today). A later `oneOf` keyed on `cardType` in `card.yaml` would go through the same pipeline.
- **AsyncAPI for events.** There are no events now (Kafka was reverted). When there are, their payloads `$ref` the same `contracts/schemas/`.
- **`/v2` versioning.** Add it when the first breaking change is actually needed.

## Critical files

- Part A: `CollectionsDB/Persistence/Migrations/20261130100605_InitialCreate.cs`, `CollectionsDB/Program.cs`, `CollectionsDB/CollectionsService.csproj`, new `CollectionsDB/Persistence/Sql/sync_versioning.sql`, `CollectionsDB/Persistence/CollectionsDBContext.cs`
- Part B: new `contracts/**`, `CollectionsDB/Api/Contracts/**`, `CollectionsDB/Api/Mapping/CollectionMapper.cs`, `CollectionsDB/Api/Users/CurrentUser.cs`, `SaveAppGateway/build.gradle*`, `ProfileHeaderFilter.java`, `SaveApp-UI/package.json`, `libs/shared/models/src/lib/*.ts`, `libs/data-access/src/lib/collections-db.ts`, `libs/feature-inputs/src/lib/input/card-suggest.service.ts`, `scripts/gen-schemas.sh`
- Part D: `CollectionsDB/Persistence/CollectionsDBContext.cs` (default schema and history table), the `Persistence/Sql/` read-view SQL, `TombstonePurgeService` and the raw SQL in `EfSyncRepository` (schema-qualified names), the AppHost Postgres resource (init script with roles, grants and the extension), new `contracts/db/collections_read.yaml`
- Docs: `CLAUDE.md`, the root README, the CollectionsDB, SaveAppGateway and SaveApp-UI READMEs (a new `contracts/` folder gets its own README, linked from the root)

## Verification

- **Part A:**
  1. Run `dotnet ef migrations remove && dotnet ef migrations add InitialCreate` and check that the new migration has no raw SQL.
  2. Start the service on a fresh DB, then run `\df next_user_version` and `SELECT tgname FROM pg_trigger WHERE NOT tgisinternal`; all four triggers must exist.
  3. Restart once more: the second run must succeed (the SQL is idempotent).
  4. Under `aspire run`, create and then delete a card, and check that `GET api/Sync/changes` returns its version and its tombstone.
- **Part B:**
  1. Running `gen-schemas.sh` twice leaves `git diff` empty.
  2. Add an optional field to `card.yaml`: all of C#, Java and TS pick it up after a build.
  3. Rename a field: all three builds fail where it's used, and `oasdiff breaking` flags it.
  4. `dotnet build`, `./gradlew test` and `npx nx run-many -t test -p data-access feature-cards feature-inputs ui` pass.
  5. Run everything once on web and on Android (after clearing the local DB) and check that `cardType` and `kind` travel as strings.
- **Part D:**
  1. Signed in as a reader role, `INSERT INTO collections.cards` fails and `SELECT` on `collections.cards` fails.
  2. As the reader, `SELECT` from `collections_read.cards_v1` returns 0 rows without `app.user_id` and only that user's cards with it set.
  3. The view-columns CI test fails after a column is removed from the view.
  4. Sync, the tombstone purge and the triggers still work under the `collections` schema.
