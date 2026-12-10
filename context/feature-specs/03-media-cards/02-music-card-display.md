# 02 – Music card display (client)

## Goal
An `AUDIO` card shows a compact player that looks like a phone's media notification: a music icon, the title (`card.key`), play/pause, a seek bar you can drag to jump through the song, and `m:ss / m:ss`. It works the same on web and mobile.

## Implementation
1. New `SaveApp-UI/libs/feature-cards/src/lib/types/audio-card/` (`.ts`, `.html`, `.scss`). `AudioCardComponent extends CardBuilderComponent`, the same shape as `image-card`, and it renders inside `<save-app-card-builder [card]="card">`.
2. Register it in `registry/card-registry.ts`: `[CardType.AUDIO, AudioCardComponent]`. Export it from `feature-cards/src/index.ts` if `ImageCardComponent` is exported there.
3. View mode:
   - A hidden `<audio preload="metadata" [src]="card.value">`, reached through `viewChild`.
   - Signals `playing`, `current` and `duration`, updated from the `play`, `pause`, `ended`, `timeupdate` and `loadedmetadata` events.
   - A play/pause button calls `audio.play()` / `audio.pause()`. Handle the promise `play()` returns, which rejects when the source is bad. Show a short "Can't play this" state instead of an unhandled error.
   - The seek bar is `<input type="range" min="0" [max]="duration()" step="0.1">`. Its `input` event sets `audio.currentTime`.
   - The time label is `m:ss / m:ss`, using a tiny formatter in the component file.
4. **One song at a time.** When this card's audio fires `play`, pause every other `<audio>` on the page: a `document` listener in the capture phase (`play` doesn't bubble) that pauses any audio that isn't `event.target`. A few lines, and no service.
5. Edit mode: the key textarea, plus a "Replace…" file input (`accept="audio/*"`) that reads a data URL, the same as `ImageCardComponent.handleImageInput`.
6. Accessibility:
   - The play/pause button's `aria-label` follows its state ("Play" / "Pause").
   - The range has `aria-label="Seek"` and `aria-valuetext` set to the current time.
   - Controls work from the keyboard (native button and range).
7. Styling: it follows the existing card look and both themes (`ThemeService`). Desktop and mobile get the same compact layout.

## Scope Limits
- No composer changes (03). Create test cards through the API or by temporarily setting the type.
- No Media Session / lock-screen controls, no playlist or queue, and no Spotify/YouTube embeds.
- No shared player service: each card owns its `<audio>`.

## Dependencies
- 01 (the `AUDIO` enum). No new packages.

## Check When Done
- [ ] `npx nx test feature-cards` and `npx nx lint feature-cards` pass. A spec covers the time formatter, and that a seek sets `currentTime`.
- [ ] Web: an AUDIO card with a data URL and one with a direct `.mp3` URL both play, pause, seek and show the duration.
- [ ] Starting a second card pauses the first one.
- [ ] A bad source shows the "Can't play this" state and throws no console error.
- [ ] Android WebView: playback and seeking by drag work, and the layout fits the mobile card width.
- [ ] `SaveApp-UI/README.md` lists the AUDIO card component.
