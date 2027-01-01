# 01 – Store, MediaService and signed links

## Goal
The app can upload a file to SeaweedFS and read it back through signed links on the gateway's address. Nothing uses it yet.

## Implementation

### 1. Check first
Everything depends on this, so try it before building the rest: **a link signed for SeaweedFS's internal address works through the gateway** for PUT, GET and GET with `Range`, also through Funnel.

- The signature covers the host and the path. The gateway must send the internal host, and the path left after `StripPrefix` must be the signed one.
- SeaweedFS may use `X-Forwarded-Host` / `X-Forwarded-Prefix` when it checks a signature, and Funnel adds forwarded headers. Remove them on this route.
- The AWS SDK for .NET may add checksums the store doesn't expect: set `RequestChecksumCalculation` to `WHEN_REQUIRED`.

**If it can't be made to work, stop and ask.** The design changes then.

### 2. AppHost
- Container `seaweedfs`: a pinned image tag, the S3 port, a memory limit, and a data volume when `IsPersistent`. Its access key and secret are generated, persisted parameters, like the service passwords.
- **No anonymous access.** Without a configured identity the store may accept unsigned requests, and the gateway path needs no login.
- `media-service` on port 5062, after the database, the store and `collections-service` (which creates the read view used in 02). Its database login comes from `AddServiceLogin`.
- `Postgres/init/40-media.sh`, modelled on `30-search.sh`: role `media_service` (in `shared_reader`) and its schema `media`.
- The gateway gets `MEDIA_SERVICE_URL` and `MEDIA_STORE_URL`. `MEDIA_STORE_URL` must be exactly the address MediaService signs for.

### 3. MediaService
`MediaService/` with `src/` and `tests/`, .NET 10, namespace `SaveApp.Media`, built like SearchService: `AddServiceDefaults`, `AddCurrentUser`, `UseUnauthorizedAs401`, EF with one squashed `InitialCreate`. It uses the AWS S3 SDK and no SeaweedFS-specific API. It creates the bucket `media` at startup.

Table `media.files`, with a global query filter on the user:

| Column | Type | Notes |
|---|---|---|
| `user_id` | text | Primary key, with `id`. The same id from two users is two files |
| `id` | uuid | Chosen by the client |
| `content_type` | text | |
| `size` | bigint | Declared by the client, checked by `confirm` |
| `status` | text | `PENDING`, `READY` or `DELETING` (02) |
| `created_at` | timestamptz | |
| `unused_since` | timestamptz, null | Default `now()`. Null while a card uses the file (02) |

Object key: `<userId>/<fileId>`.

Endpoints, all for the signed-in user:

| Endpoint | Body | Answer |
|---|---|---|
| `POST api/Media/uploads` | `{ files: [{ id, contentType, size }] }`, at most 50 | Per file: `id`, and a signed PUT `url` with `expiresAt`, or `ready: true` if it is already there |
| `POST api/Media/confirm` | `{ ids }`, at most 50 | Per id: `ready` true or false |
| `POST api/Media/links` | `{ ids }`, at most 50 | Per `READY` file: `id`, a signed GET `url`, `expiresAt`. Other ids are left out |

- **`uploads`** answers 400 for a file over `Media:MaxFileBytes` (default 20 MB) or a type other than `image/*` / `audio/*`. `image/svg+xml` is refused, because it can carry scripts. Links last 15 minutes. Repeating the call is safe.
- **`confirm`** asks the store for the object (HEAD) and compares its size with the declared one. If they match: `READY`, and `unused_since` is set to now, so the card has 7 days to arrive. If not: `ready: false`, and the row goes back to `PENDING`. It checks the store every time, also for a `READY` row.
- **`links`** last 1 hour.
- URLs are relative to the API base (`/files/media/<key>?…`), since web and mobile use different bases.
- The store is unreachable: 503.

### 4. Gateway
- `/api/Media/**` → `MEDIA_SERVICE_URL`, login required.
- `/api/files/**` → `MEDIA_STORE_URL` with `StripPrefix=2`. It limits the request size (slightly over 20 MB) and removes `Authorization`, `X-Profile` and the forwarded headers.
- `SecurityConfig`: `permitAll` on `/api/files/**` for **GET and PUT only**.
- The bytes are streamed and never buffered whole.

### 5. Contracts, CI, docs
- `contracts/schemas/media.yaml` and the three paths in `collections-api.yaml`.
- `verify.yml`: `MediaService/` in the backend paths and test jobs.
- `MediaService/README.md`, linked from the root README. Update the AppHost and gateway READMEs, `contracts/README.md` and CLAUDE.md.

## Scope Limits
- No client change, and no cleanup (02).
- No event when a file is ready, no thumbnails, no storage limit per user.
- The declared content type isn't compared with the bytes.

## Dependencies
- None. Dev databases need a fresh Postgres volume for the new role and schema.

## Check When Done
- [ ] The check in step 1 passed through the gateway, and through Funnel.
- [ ] Integration tests, with real SeaweedFS and Postgres containers:
  - [ ] Upload, confirm and read back give the same bytes, and `Range` returns 206.
  - [ ] A missing object, or one with the wrong size, is not confirmed.
  - [ ] Every call can be repeated, and a file already there isn't uploaded again.
  - [ ] A file over the limit, an SVG and a type such as `text/html` get 400.
  - [ ] Another user's file gets no link and isn't confirmed. The same id from two users stays two files.
  - [ ] Without `X-Profile`: 401.
  - [ ] `media_service` can't read `collections.*`.
- [ ] Gateway tests: both routes; `/api/files/**` needs no token for GET and PUT but does for DELETE and POST; `/api/Media/**` without a token gets 401.
- [ ] Against the running stack, these get 403: no signature, a changed path, an expired link, a PUT with a read link, and listing the bucket.
- [ ] Uploading several 20 MB files at once doesn't make the gateway's memory grow with their size.
- [ ] `redocly lint` and `scripts/check-breaking.sh feat/media-storage` pass.
