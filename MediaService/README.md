# MediaService

Gives the app signed links to upload and read image and audio files, and keeps a record of each file. The files are in an S3-compatible store (SeaweedFS). **The bytes never pass through this service**: the gateway streams them between the app and the store. No client uses it yet.

## Upload and read

```mermaid
sequenceDiagram
    participant App
    participant GW as Gateway
    participant M as MediaService
    participant PG as Postgres
    participant S as SeaweedFS
    App->>GW: POST /api/Media/uploads (id, type, size)
    GW->>M: with X-Profile
    M->>PG: write the row, PENDING
    M->>S: HEAD: is it already there?
    M-->>App: PUT link (15 min), or ready: true
    App->>GW: PUT /api/files/media/... (no login)
    GW->>S: PUT /media/...
    App->>M: POST /api/Media/confirm (through the gateway)
    M->>S: HEAD: there, with the declared size?
    M->>PG: READY, unused_since = now
    M-->>App: ready: true
    App->>M: POST /api/Media/links (through the gateway)
    M-->>App: GET link (1 hour), for READY files only
    App->>GW: GET /api/files/media/... (Range works)
```

- **A signed link is the permission.** The signature covers the method, the store's address, the path and the expiry. Changing any of them gives 403. Anyone who has the link can use it until it expires.
- **Links are signed for the store's internal address** (`Media:Store:Endpoint`), and the gateway must send requests to exactly that address (`MEDIA_STORE_URL`). See the [gateway](../SaveAppGateway/README.md#media-files).
- **URLs are relative to the API base** (`/files/media/…`), since web and mobile have different bases.
- **Every call can be repeated, or run twice at once.** `uploads` and `confirm` ask the store every time, also for a `READY` file. `uploads` answers `ready: true` only when `confirm` would.
- **Allowed types:** `image/*` and `audio/*`, without SVG or other XML types, which can carry scripts. The read link fixes the response's type to the declared one, so the type sent with the PUT doesn't matter. The bytes themselves are not checked.
- **An upload link can be used again until it expires,** also after `confirm`. It can only overwrite that one file.
- The store doesn't answer within 5 seconds (one retry): `uploads` and `confirm` answer **503**. `links` needs no store.

## Data model

Schema `media`, owned by the role `media_service`. That role can also read the `collections_read` views, but never `collections.*`.

```mermaid
erDiagram
    files {
        text user_id PK "query filter"
        uuid id PK "chosen by the client"
        text content_type "lower case, no parameters"
        bigint size "declared; confirm compares it with the object"
        text status "PENDING, READY or DELETING"
        timestamptz created_at
        timestamptz unused_since "default now(), null while a card uses the file"
    }
```

The object's key is `<userId>/<fileId>` in the bucket `media`, which the service creates at startup. The same id from two users is two files.

Nothing sets `DELETING` or a null `unused_since` yet: they are for the cleanup of unused files. A `DELETING` file is never confirmed or linked. `uploads` starts it again.

## Run

Under Aspire it starts as `media-service` on port 5062, after the database, `seaweedfs` and `collections-service`. The gateway sends `/api/Media/**` here. A direct call needs an `X-Profile: {"id":"…","name":"…"}` header.

| Setting | Meaning |
|---|---|
| `MediaDB:ConnectionString` | Postgres, as `media_service` |
| `Media:MaxFileBytes` | Largest file (default 20 MB). The gateway's own limit is 21 MB: raise both |
| `Media:Store:Endpoint` | The store's S3 address. Must equal the gateway's `MEDIA_STORE_URL` |
| `Media:Store:AccessKey`, `Media:Store:SecretKey` | The store's identity |

Only the S3 API is used, so another S3 store needs only other settings. Reset the Postgres and SeaweedFS volumes together: otherwise files have no record, or records have no file.

There is one squashed `InitialCreate`. On a schema change, delete `MediaService/src/Persistence/Migrations` and regenerate it from `CollectionsDB/` (where the `dotnet-ef` manifest is):

```bash
dotnet ef migrations add InitialCreate -o Persistence/Migrations --namespace SaveApp.Media.Persistence.Migrations --project ../MediaService/src --startup-project ../MediaService/src
```

EF writes the snapshot to `src/SaveApp/Media/Persistence/Migrations/`: move it to `src/Persistence/Migrations/`.

## Tests

```bash
dotnet test MediaService/tests/MediaService.Tests              # unit, no Docker
dotnet test MediaService/tests/MediaService.IntegrationTests   # Docker + postgres-vector:latest
```

The integration tests run the real `Program.cs` with a real SeaweedFS (the AppHost's image and arguments) and a Postgres with the AppHost's init scripts. They use the links on the store directly; the gateway's part is in its own tests.
