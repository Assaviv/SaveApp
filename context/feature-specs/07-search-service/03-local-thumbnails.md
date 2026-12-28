# 03 – Source thumbnails from the local store

## Goal
After 02, the chat's `cards` event has no uploaded media. The source chips take the picture from the card in Dexie instead, and show only the type icon when the card isn't stored on this device.

## Implementation
1. **`data-access`.** Add `getLocalCard(id): Promise<CardResponse | undefined>` to `CollectionsApi`, the Dexie store and `CollectionsFacade`. It is one primary-key read of the `cards` table. It never sends a request and never triggers `loadCards`.
2. **`feature-chat`.** When the `cards` event arrives, show the chips at once. Then, for each IMAGE card without a value and each AUDIO card without a `cover`, look up the local card and use its media for the thumbnail.
   - Only the thumbnail comes from the local card. The text and `collectionId` stay the server's.
   - A failed or empty lookup leaves the chip as it is. It must never delay or break the answer stream.
   - Put the merge in a small function next to `preview()` in `card-preview.ts`. `preview()` still never returns an audio `src`.
3. **Docs.** The chat and data-access parts of `SaveApp-UI/README.md` and CLAUDE.md.

## Scope Limits
- No download of missing media. A collection that was never opened on this device shows the icon, and opening the source loads the collection as today.
- A linked image keeps working as today, since its URL is in the event.

## Dependencies
- None. Today's server still sends the media, so this changes nothing visible until 02.

## Check When Done
- [ ] `getLocalCard` returns a stored card, returns `undefined` for an unknown id, and sends no request.
- [ ] `card-preview` / `vector-search` tests:
  - [ ] An uploaded IMAGE and an AUDIO cover get their thumbnail from the local card.
  - [ ] An unknown card shows only the icon.
  - [ ] A linked image is not looked up.
  - [ ] A failing lookup doesn't affect the answer.
- [ ] `npx nx run-many -t lint test build` passes for `data-access`, `feature-chat` and both apps.
- [ ] Checked on web and mobile, together with 02.
