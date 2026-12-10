# 04 – Audio tags: cover, title, artist, album

## Goal
When the user uploads an audio file, the app reads its tags. The title fills the card's title, the artist and album show under it, and the embedded cover art becomes the card's background. Search and chat find a song by its title, artist or album.

## Implementation
**Groundwork (already done on this branch):**
- Contract: `AudioCardValue { src (required), artist?, album?, cover? }` in `contracts/schemas/card.yaml`, listed in `collections-api.yaml`. It is the value of every AUDIO card: an upload (`src` = data URL) and a link (`src` = URL) alike. A bare string is no longer an AUDIO value (no compat: pre-production).
- `music-metadata` (v13) is a dependency of `SaveApp-UI`.
- `readAudioFile(file)` in `@save-app/ui` (`libs/ui/src/lib/media/audio-tags.ts`) returns `{ value: AudioCardValue, title? }`. It loads `music-metadata` on demand, which keeps it out of the initial bundle. It shrinks the cover to a 512px JPEG and leaves out missing or unreadable tags; a file with broken tags still makes a card.

**A. Composer (`libs/feature-inputs`)**
1. `pickMedia`, for an audio file: `await readAudioFile(file)`. The value becomes the `AudioCardValue`, and the key is prefilled from `title`, or from the file name if there is no title (only when the key is empty). The type is still set before the value. Images are unchanged (a data-URL string).
2. Link: an AUDIO link value is `{ src: normalizeUrl(link) }`, built in `normalizeValue`.
3. Everything that treated the value as a string handles the object: `isMediaFile` (checks `src`), the `<audio>` preview (`src`), and the required validator. If the preview has a `cover`, show it.
4. Tests: mock `readAudioFile` (`@save-app/ui`). An audio file gives an object value and a key from its title; an `.mp3` link gives `{ src }`.

**B. Card display (`libs/feature-cards`, `AudioCardComponent`)**
1. Read `card.value` as `AudioCardValue` (`src`, `artist`, `album`, `cover`).
2. With a `cover`: it is the card's background (`background-size: cover`) under a dark gradient that keeps the text readable in both themes, and it replaces the music-icon tile. Without a cover the card looks as it does today.
3. A second line under the title: `artist · album` (whichever exist), ellipsis on overflow.
4. Edit mode "Replace…": use `readAudioFile` too, and replace the whole value (old tags must not stay on a new song). It does not overwrite the key.
5. Tests: the meta line is built from whichever of artist and album exist, and the cover style is present only with a cover.

**C. Backend (`CollectionsDB`)**
1. `Card.ToText()` for AUDIO: `Key`, plus `artist` and `album` from the value when present (e.g. `"Song · Artist · Album"`), never `src` or `cover`. IMAGE stays key-only. Read the JSON through the generated `SaveApp.Contracts.AudioCardValue` if NSwag emits it; otherwise use `JsonElement.TryGetProperty`. Don't hand-write a DTO.
2. Docs: README and CLAUDE.md lines about `Card.ToText()`.

**Docs (A and B):** CLAUDE.md and `SaveApp-UI/README.md` describe the AUDIO value shape and the tag reading. Each agent edits only its own lines.

## Scope Limits
- No tags for audio links: reading them would download the file, and CORS usually blocks it. That comes with MinIO or a server-side lookup.
- No Spotify lookup and no MinIO.
- The image card is unchanged.

## Dependencies
- 03 (this branch starts from it). `music-metadata` is the only new package.

## Check When Done
- [ ] `npx nx test ui`, `feature-inputs`, `feature-cards` (only the 5 known `card-builder-component.spec.ts` failures) and lint for each. `dotnet build` passes.
- [ ] `save-app-web` builds, and `music-metadata` is in a lazy chunk, not the initial bundle.
- [ ] Web: an mp3 with tags and a cover makes a card with that title, artist · album and the cover as its background. An mp3 without tags looks as before. Replace with another song swaps the cover and tags.
- [ ] An m4a or flac file works too.
- [ ] Chat: "songs by <artist>" finds the card.
- [ ] Android: pick a tagged song and check the card.
