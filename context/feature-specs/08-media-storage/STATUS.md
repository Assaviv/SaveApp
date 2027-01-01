# 08 – Media storage — status

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 01 | [Store, MediaService and signed links](01-media-service.md) | AppHost + `MediaService` (new) + Gateway + contracts | – | 🟨 In review | [#131](https://github.com/Assaviv/SaveApp/pull/131) |
| 02 | [Clean up unused files](02-cleanup-unused-files.md) | `MediaService` | 01 | ⬜ Not started | |
| 03 | [Show stored media](03-show-stored-media.md) | Client (`libs/data-access`, `libs/feature-cards`, `libs/feature-chat`) | 01 | ⬜ Not started | |
| 04 | [Background uploads](04-background-uploads.md) | Client (`libs/data-access`, `libs/feature-inputs`, `libs/feature-cards`, `libs/ui`) | 03 | ⬜ Not started | |
| 05 | [Remove base64](05-remove-base64.md) | CollectionsService + SearchService + MediaService + Client + contracts | 02, 04 | ⬜ Not started | |

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ❌ Dropped

Issue: [#123](https://github.com/Assaviv/SaveApp/issues/123).

## Context
Uploaded images and songs are stored as base64 inside `cards."Value"`, so they travel through every sync response, the outbox and the phone's local DB. About 20 songs can block sync for good (maintenance note `03-media-stalls-sync`), and files over 20 MB are refused.

After this feature the files are in an S3-compatible store and a card holds only a reference. A user can add 20 songs at once and move on.

```
1. App: saves file + card + outbox change in ONE local transaction; the card shows at once
2. App → MediaService         POST api/Media/uploads → signed PUT links
3. App → gateway → SeaweedFS  PUT the bytes, 3 files in parallel, with progress
4. App → MediaService         POST api/Media/confirm → which files are really there
5. App → CollectionsService   the normal outbox change, with "media:<fileId>" in the value

Read: POST api/Media/links → signed GET links → <img> / <audio>
```

## Key decisions
- **File first, then card.** Postgres and the store can't share a transaction, so one is written first. This order can only leave an unused file, which is invisible and gets cleaned up. The server never gets a card whose file is missing.
- **The user doesn't wait.** Cards show on the device at once with a progress bar, and the upload runs in the background. Adding media works offline.
- **The reference is the string `media:<uuid>`,** as an IMAGE value and as an AUDIO `src` / `cover`. Card shapes don't change.
- **The client picks the file id,** like card and collection ids, so every step can be repeated safely.
- **Signed links on the gateway's own address.** The gateway streams `/api/files/**` to SeaweedFS. Funnel doesn't change and the store stays private. The signature replaces the login token on that path, because `<img>` and `<audio>` can't send one.
- **MediaService owns the files:** links, the record of each file, and cleanup. It never carries the bytes. CollectionsService only stores the reference and doesn't check it.
- **SeaweedFS, through the S3 API only,** so the store can be replaced by configuration.
- **Cleanup reads the cards read view,** not Kafka events. A file is deleted after 7 days without a card.
- **The device keeps a file until the server has its card.** This is what makes every failure below repairable.
- **20 MB per file,** now a server setting. Each file is one plain upload.
- No backward compatibility (pre-production).

## What happens when something fails

| Failure | Result | Spec |
|---|---|---|
| Upload fails, the app closes, or the device is offline | The file waits on the device and is retried. Its card waits; other changes keep syncing | 04 |
| MediaService or SeaweedFS is down | The same: only cards with new files wait | 04 |
| The file is uploaded, but its card is never sent | Unused file, removed after 7 days | 02 |
| The file was removed before its card was sent | `confirm` says it is missing, so the app uploads its local copy again | 04 |
| The card's response is lost | The outbox sends it again; creates are idempotent, as today | – |
| An upload link expires | The app asks for a new one | 04 |
| A read link expires | The app asks for a new one, and a song keeps its position | 03 |
| The card or its collection is deleted | The file becomes unused, removed after 7 days | 02 |
| Cleanup stops midway | The next run finishes it | 02 |

### Considered and rejected
- **MinIO:** the free edition was archived in 2026 and gets no more security fixes.
- **Cloudflare R2:** nothing to run or back up, but files leave the machine and dev still needs a local store. Possible later, since only the S3 API is used.
- **Garage:** lighter, but supports less of S3.
- **Card first, file later:** other devices see the card sooner, but it stays broken for good if the first device is lost.
- **Waiting for the upload before creating the card:** simpler client, but no offline use, and closing the app loses the cards.
- **A separate public address for the store:** the bytes skip the gateway, but it needs another Funnel port and CORS rules, and exposes the store.
- **Bytes through MediaService:** every upload would load a .NET service for no gain. Processing runs after the upload either way.
- **Login on every file:** a leaked link would be useless, but the app would have to download a whole song before playing it.
- **Tracking used files from Kafka events:** needs a consumer and version rules, and a late event could delete a file in use.

## Known limits
- **Anyone with a link can use it until it expires:** 15 minutes for an upload, 1 hour for a read.
- **File content is checked only after the upload,** and only its size. The declared type is trusted.
- **Another device sees a new media card only once its upload is finished.**
- **If a device is lost before it uploads, its files are lost,** as with any change still in the outbox.
- **No backups** of the SeaweedFS volume, and **no storage limit per user.** Add both before there are real users.
- **Reset the Postgres and SeaweedFS volumes together.** Otherwise cards point to missing files, or files have no record and are never cleaned up.
- From the phone, Tailscale Funnel's own bandwidth limit may set the upload speed.

## Out of scope, planned for
- **Thumbnails**, needed for the Photos view ([#128](https://github.com/Assaviv/SaveApp/issues/128)).
- **AI processing** (tags, categories, transcripts). It starts after `confirm`: MediaService publishes a "file ready" event, and a worker reads the file from the store over the internal network.
- Files over 20 MB in resumable parts, video included.
- Images and audio from Android's share sheet, which accepts only text today.

## Related
- Maintenance note `03-media-stalls-sync`: solved by 05.
- Maintenance note `01-outbox-blocked-by-4xx`: still open. **Fix it before 04**, because held changes wait longer, so another device is more likely to delete the card in the meantime.
- [#53](https://github.com/Assaviv/SaveApp/issues/53) (switching users on one device): its fix must also clear the new `files` table.

## Branches
- Feature branch: `feat/media-storage`. Sub-feature PRs go **into it**, not into `main`. One PR then merges it into `main`.
