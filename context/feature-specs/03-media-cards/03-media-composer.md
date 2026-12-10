# 03 – Media composer (client)

## Goal
The composer's Image chip becomes **Media**. The user either uploads a file or pastes a link. The composer sets the card type to `IMAGE` or `AUDIO` from what it gets, and shows the matching preview. Both apps get this, since they share `CardComposerComponent`.

## Implementation
All in `SaveApp-UI/libs/feature-inputs/src/lib/composer/` unless noted.
1. `TYPE_OPTIONS`: rename the IMAGE entry to label **Media** (it stays `type: IMAGE`, with a new icon if wanted). There's no separate AUDIO chip. The chip is active when `type()` is `IMAGE` **or** `AUDIO`. `option` still resolves for AUDIO: map AUDIO to the Media option.
2. The `image-pick` template block becomes `media-pick`. It shows for IMAGE and AUDIO:
   - **Upload:** `<input type="file" accept="image/*,audio/*">`. `pickImage` becomes `pickMedia`:
     - It sets the type from `file.type` (`audio/*` → AUDIO, else IMAGE) **before** patching `valueInput`. A type change resets `valueInput` through the `inputType$` subscription, so the other order loses the file.
     - If the key is empty, it prefills it with the file name minus the extension.
     - **Size guard:** refuse files over ~20 MB with a short inline message. As base64 a file grows by a third, and Kestrel's 30 MB default body limit would 413 the outbox POST on every retry and block every change queued after it. Comment: `shortcut: size cap until uploads go to MinIO`.
   - **Link:** a URL input in the same block, using `urlValidator` / `normalizeUrl` from `link-url.ts`. On a valid URL, the type comes from its path: `.mp3 .m4a .ogg .oga .wav .flac .aac .opus` → AUDIO, otherwise IMAGE. Comment: `shortcut: type from the file extension; replace with server-side metadata extraction (Spotify etc.)`. Put the detection in a small `media-type.ts` next to `link-url.ts`, not in the component.
   - **Preview:** `<img>` for IMAGE, a small native `<audio controls>` for AUDIO, and "Remove" for both (`clearImage` → `clearMedia`, which also returns the type to IMAGE).
3. `valueValidators`: AUDIO is required, like IMAGE. `normalizeValue`: a link value (not `data:`) for IMAGE/AUDIO goes through `normalizeUrl`, and a data URL passes through unchanged.
4. `libs/feature-inputs/src/lib/input/inputs-managment.service.ts`: the mobile ➕ cycles `Object.values(CardType)`. Filter out `AUDIO`, so ➕ steps through chips, not types (`// AUDIO has no chip: the Media chip picks it`).
5. Paste: an image or audio URL pasted while the Media chip is active fills the link field (the existing paste flow already targets the last text field).

## Scope Limits
- No change to how values are stored (still a data URL or a URL string), and no MinIO.
- No metadata lookup for Spotify/YouTube links. Such a link becomes an IMAGE today under the extension rule. Show a hint ("Spotify links coming soon") instead of a broken card: if the host is a known music service, refuse it with that message.
- AI suggestions stay KEY_VALUE/STORY only.

## Dependencies
- 01 (the enum) and 02 (an AUDIO card must render once created). No new packages.

## Check When Done
- [ ] `card-composer.component.spec.ts` / `media-type.spec.ts` cover:
  - an audio file sets AUDIO, keeps the value and prefills an empty key
  - an image file sets IMAGE
  - a file over the cap is refused, with no value set
  - an `.mp3` link gives AUDIO, a `.png` link gives IMAGE, and a Spotify link shows the hint
  - Remove clears the value and returns to IMAGE
- [ ] `inputs-managment.service.spec.ts`: ➕ never lands on AUDIO.
- [ ] `npx nx test feature-inputs` and `npx nx lint feature-inputs` pass.
- [ ] `aspire run`, web:
  - upload an mp3, then play, seek and reload; the card survives sync
  - add an image by link
  - ask the RAG chat about the song's title; the card is found
- [ ] Android: upload a song from the file picker, check ➕ skips AUDIO, and check the card syncs after resume.
- [ ] CLAUDE.md (`feature-inputs` section: the Media chip, upload or link, the size guard) and `SaveApp-UI/README.md` are updated.
