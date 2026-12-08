# contracts

The source of truth for every wire shape, as OpenAPI 3.1. Each stack generates its models from here, so a stale copy is a compile error instead of a silent mismatch.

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
| CollectionsDB (C#) | `NSwag.MSBuild`, DTOs only, on `dotnet build` | `CollectionsDB/obj/Contracts.g.cs`, not committed |
| SaveAppGateway (Java) | Gradle `org.openapi.generator` (`spring`, models only), before `compileJava` | `SaveAppGateway/build/generated/contracts`, not committed |
| SaveApp-UI (TS) | `openapi-typescript --enum` (`npm run gen:api`) | `libs/shared/models/src/lib/api.generated.ts`, **committed** |

## Changing a schema

1. Edit the YAML.
2. Run `scripts/gen-schemas.sh` from the repo root: it lints (`redocly lint`, config in `redocly.yaml`), regenerates the TS file and builds C# and Java.
3. Fix the compile errors in every stack, then commit the YAML and `api.generated.ts` together.

Drift check (there is no CI, so run it before pushing): `scripts/gen-schemas.sh && git diff --exit-code`.

## DB view contracts

Other services read CollectionsService's data only through the views in `db/collections_read.yaml` (they return just the user in `SET LOCAL app.user_id`; see CollectionsDB's README). A view is a contract like the API: add columns at the end only, and make a breaking change as a new `*_v2` view. Readers map rows to the generated models of the `$ref`'d schemas.

`scripts/check-db-contracts.sh` fails when the live views' columns (name, order, Postgres type) differ from that file. It needs a running DB where the service has started, so `gen-schemas.sh` doesn't call it; run it after changing a view:

```bash
PSQL="docker exec -i <postgres container> psql -U postgres -d collections" scripts/check-db-contracts.sh
```
