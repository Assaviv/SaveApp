# 02 – Clean up unused files

## Goal
A file that no card has used for 7 days is deleted. This covers uploads whose card never arrived, deleted cards and collections, and replaced files. A file in use is never deleted.

## Implementation
`MediaCleanupService`, a daily background job like `TombstonePurgeService`. It is a system job over all users, so it bypasses the query filter on purpose.

For each user who has files:

1. **Find the files in use.** In one transaction, set `app.user_id`, then collect every `media:` reference from the user's IMAGE and AUDIO cards in `collections_read.cards_v1`: the value of an IMAGE, the `src` and `cover` of an AUDIO. Archived cards count.
   - Read **`value_without_media`**. `value` is null for media cards until 05, so every file would look unused.
   - If this read fails, skip the user. Never treat a failure as "no cards".
2. **Update `unused_since`.** Used: null. Not used and null: now.
3. **Mark.** Not used and `unused_since` over 7 days ago: `DELETING`. The `UPDATE` checks `unused_since` again, so a `confirm` that arrived since step 1 keeps the file.
4. **Delete.** For each `DELETING` row, lock the row, check the status again, delete the object, then the row, and commit. Deleting a missing object is not an error.

- A crash leaves `DELETING` rows, and the next run finishes them.
- `confirm` answers `ready: false` and `links` leaves the file out for a `DELETING` row.
- `uploads` for a `DELETING` row waits for the lock, then starts the file again as `PENDING`. A new upload is therefore never deleted by an old cleanup.

**Why 7 days:** the time starts again at each `confirm`, which the app calls just before sending the card. 7 days also covers a device that goes offline between the two.

**Settings:** `Media:UnusedRetentionDays` (7) and `Media:CleanupInterval` (1 day).

**Metrics** (meter `MediaService.Files`): `media.files.deleted` (counter) and `media.files.delete_failed` (counter).

## Scope Limits
- No Kafka consumer.
- No search for objects that have no row. `uploads` writes the row before it gives a link, so these only appear when one volume is reset without the other.
- No undo for a deleted card.

## Dependencies
- 01.

## Check When Done
- [ ] Integration tests, with a controllable clock:
  - [ ] A file used as an IMAGE value, an AUDIO `src` or an AUDIO `cover` is kept, however old it is. So is one used by an archived card.
  - [ ] A file without a card is kept for 7 days, then its object and row are gone.
  - [ ] After its card, or the card's whole collection, is deleted, the file goes 7 days later.
  - [ ] A file that gets a card again within 7 days is kept.
  - [ ] A `confirm` between steps 1 and 3 keeps the file.
  - [ ] A `DELETING` row left by a crash is finished by the next run.
  - [ ] Uploading again during the cleanup ends with the new file present and `READY`.
  - [ ] When the view can't be read, nothing is deleted.
  - [ ] One user's cards never keep or delete another user's file.
- [ ] `MediaService/README.md` explains the rule and the settings.
