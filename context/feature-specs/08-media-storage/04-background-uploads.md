# 04 – Background uploads

## Goal
The user picks one or many files and the cards appear at once. Files upload in the background, several at a time, with progress on each card. Each card is sent to the server only once its file is there, and nothing else waits for it.

## Implementation

### 1. Saving locally
- `createCard` and `updateCard` (facade, `CollectionsApi`, Dexie store) also take the card's new files. The `files` rows (`pending`), the card and the outbox change are written in **one Dexie transaction**: all or nothing.
- The card's value holds `media:<uuid>` from the start, with an id made on the device.
- On the first file, ask for `navigator.storage.persist()`, so the browser doesn't clear files that aren't uploaded yet.
- If the device has no room for the file, tell the user and save nothing.

### 2. `media-uploader.ts`
- Uploads `pending` files, **3 at a time**, while `SYNC_ACTIVE` is true. It starts when a file is added and when sync becomes active, so it continues after a restart.
- It asks for links only for the files it is about to send, so links don't expire in the queue. A 403 from the store means the link expired: get a new one.
- After the PUT it calls `confirm`. When the file is there, the state becomes `uploaded` and a sync pass runs.
- A network error, 5xx or 429 is retried with growing waits, without a limit. One bad file doesn't hold up the others.
- A 400 from `uploads` won't pass on a retry. The file is marked as refused and the card says so.
- A Web Lock lets only one tab upload, like `withSyncLock`.
- Progress needs `XMLHttpRequest`. On Android use `CapacitorWebXMLHttpRequest.fullObject`, the original that Capacitor keeps. Don't send the login token: the link is the permission.

### 3. Outbox
The rules go in their own file (`held-changes.ts`), not in `dexie-collections-db.ts`. `uploadPendingChanges` still sends in order and still stops at the first failure, but it **skips held changes**.

A change is held when:
1. it refers to a file that is still `pending`, or
2. an earlier change of the **same card** is held, so a card's changes stay in order, or
3. it deletes a collection that a held `moveCard` takes a card out of. The server still has the card there and would delete it too.

**Before sending a change that refers to files,** call `confirm`:

| Answer | Action |
|---|---|
| All files are there | Send it |
| One is missing, and there is a local copy | Mark it `pending` again and hold the change |
| One is missing, with no local copy | Send it. The file was already lost, and the change may hold other edits |
| The call fails | Hold the change and go on with the others |

**Deleting a card that has held changes:** drop them and the card's pending files, and queue the delete. The server may have the card in another collection than the device, so if a held move is dropped, the delete goes to the `fromCollectionId` of the first one.

**Deleting a collection:** drop the held changes and pending files of the cards in it. For a card that was moved in by a dropped move, also queue a delete in the collection the server has it in.

### 4. Composer and cards
- The Media chip accepts several files. **One file** works as today. **Several files** show as a list that can be edited down, and saving creates one card each, in the picked order.
- A card is named from the song's title tag, else from the file name.
- Files over 20 MB, and types the server refuses, are left out with a message that names them. The rest go on.
- `readAudioFile` returns blobs. Read the tags of one file at a time, so 20 songs don't fill the memory. A cover is its own file with its own reference.
- **Replace…** on image and audio cards works the same way. The old file becomes unused (02).
- A card shows its state: progress, "Waiting for connection", or "Couldn't upload" with Retry (for a refused file: the reason, and Replace or delete).
- The picture or song is usable from the local copy during the upload.
- `cardSynced$` needs no change: the change stays in the outbox until it is sent.

## Scope Limits
- Uploads run only while the app is open. Android may pause them in the background; they continue when it comes back.
- A dropped connection starts that file again from the beginning.
- No media from Android's share sheet.
- The server still accepts base64 (05).

## Dependencies
- 03.
- Maintenance note `01-outbox-blocked-by-4xx` should be fixed first (see [STATUS](STATUS.md#related)).

## Check When Done
- [ ] Uploader tests: at most 3 at a time; a failed file is retried while the others finish; an expired link is renewed; a refused file isn't retried; pending files continue after a restart; a second tab doesn't upload the same file.
- [ ] Outbox tests:
  - [ ] A pending file holds its own card's changes, and later changes of other cards are sent.
  - [ ] Create, edit and move of one held card arrive in that order.
  - [ ] A file removed from the server is uploaded again before its card is sent.
  - [ ] With MediaService down, text cards still sync.
  - [ ] Deleting a held card sends nothing but the delete, to the collection the server has it in.
  - [ ] Deleting a collection after a held move out of it doesn't lose the moved card.
  - [ ] Deleting a collection with held cards leaves no held change or pending file behind.
  - [ ] If saving the file fails, neither the card nor the change is stored.
- [ ] Composer tests: several files make one card each, in order and with the right names; a file over the limit is named and the others are saved.
- [ ] By hand on web and Android, through Funnel:
  - [ ] Add 20 songs. The cards show at once, progress moves, and they appear on a second device.
  - [ ] Turn on airplane mode mid-upload, close the app, and reopen it online. Everything arrives, with no duplicates.
  - [ ] Stop SeaweedFS and add a text card: it syncs. Start it again: the media cards follow.
- [ ] `npx nx run-many -t lint test build` passes. SaveApp-UI README and CLAUDE.md updated.
