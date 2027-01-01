# 03 – Show stored media

## Goal
The app shows and plays cards whose value is a `media:<uuid>` reference, on web and Android. Files the user opened stay on the device and work offline. Base64 values and links keep working.

## Implementation
New files go in `libs/data-access/src/lib/media/`. `dexie-collections-db.ts` changes only by the new table.

### 1. Local files
Dexie `version(2)` adds the table `files`, with no upgrade code:

`{ id, blob, contentType, size, state: 'pending' | 'uploaded', lastUsed }`

It is separate from `cards`, so card queries never read file bytes. This spec writes only `uploaded` rows; 04 adds `pending`.

### 2. `media-api.ts`
The three calls to `api/Media`, using the generated contract types.

### 3. `media-store.ts`
Turns a card's media value into a URL to show:

| Value | URL |
|---|---|
| A link or a `data:` URL | Unchanged |
| A reference with a local copy | An object URL, released when the component no longer needs it |
| A reference without one | A signed link |
| A reference, not local, while offline or signed out (`SYNC_ACTIVE` false) | None: the card shows a placeholder |

- **Links:** requests made close together are sent as one call (at most 50 ids). A link is reused until shortly before it expires.
- **Keeping files:** a shown image, and a song once it is played, are saved to `files` in the background. A song plays from its link at once and never waits for that.
- **Limit:** `mediaCacheMaxBytes` (default 500 MB) in the `dataAccess` block of **every** environment file. Over it, remove the files with the oldest `lastUsed`.
- **Never remove** a `pending` file, or one that a change in the outbox still refers to.
- Saving fails (e.g. storage is full): show the file from its link and carry on.
- On Android, download with `CapacitorWebFetch`, as the chat does. The patched `fetch` passes the whole file through the native bridge.

### 4. Cards and chat
- `ImageCardComponent` and `AudioCardComponent` get their URL from the store. Missing media shows a placeholder, not a broken picture.
- **An expired link while playing:** on an error, ask for a new link once and continue from the same position. A second error shows "Can't play this".
- **Chat source chips** (`card-preview.ts`) resolve references through the store. `preview()` still never returns an audio `src`. A lookup never delays the answer.

## Scope Limits
- No uploads (04). To test, upload a file through the API and create a card with its reference.
- No download of files the user hasn't opened.
- No thumbnails: cards load the full image.
- No Music or Photos view.

## Dependencies
- 01.

## Check When Done
- [ ] `media-store` tests:
  - [ ] Links and `data:` URLs pass through unchanged, with no request.
  - [ ] A local copy is used without a request.
  - [ ] Several references at once make one `links` call, and a valid link is reused.
  - [ ] Over the limit, the oldest files are removed, but never `pending` ones or ones the outbox refers to.
  - [ ] A failed save still shows the file.
  - [ ] Nothing is requested while `SYNC_ACTIVE` is false.
- [ ] Component tests: placeholder for missing media; an audio error renews the link once and keeps the position; object URLs are released.
- [ ] Chat tests: an image and a cover stored as references show as thumbnails, and a failed lookup leaves the icon.
- [ ] An existing local database opens after the update, with its cards and outbox.
- [ ] By hand on web and Android, through Funnel: an image shows, a song that isn't on the device can be seeked, and both work offline once opened.
- [ ] `npx nx run-many -t lint test build` passes. SaveApp-UI README and CLAUDE.md updated.
