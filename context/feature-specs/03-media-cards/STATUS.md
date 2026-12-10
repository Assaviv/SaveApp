# 03 – Media cards (music + links) — status

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 01a | `AUDIO` in the `CardType` enum (step 1 of [01](01-audio-card-type.md)) | Contract | – | ✅ Done (on `feat/media-cards`) | |
| 01b | [Media cards embed only their key](01-audio-card-type.md) (steps 2–3) | Backend | 01a | ⬜ Not started || [#69](https://github.com/Assaviv/SaveApp/pull/69) |
| 02 | [Music card display](02-music-card-display.md) | Client | 01a | ⬜ Not started || [#70](https://github.com/Assaviv/SaveApp/pull/70) |
| 03 | [Media composer](03-media-composer.md) | Client | 01a (manual check needs 02 and 01b) | ⬜ Not started || [#71](https://github.com/Assaviv/SaveApp/pull/71) |
| 04 | [Audio tags: cover, title, artist, album](04-audio-metadata.md) | Contract + Client + Backend | 03 | 🟨 In review || [#72](https://github.com/Assaviv/SaveApp/pull/72) |

01b, 02 and 03 touch separate folders (`CollectionsDB/`, `libs/feature-cards/`, `libs/feature-inputs/`) and run in parallel.

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ⏸ Deferred

## Key decisions
- **Hybrid UX.** The composer has one **Media** chip with an Upload button and a Link field. It sets the card type to `IMAGE` or `AUDIO` from the file's MIME type or the link. Underneath they are two card types, each with its own display component. This keeps the "one component per `CardType`" registry (`cardToComponentMap`), and RAG or filters can still tell the two apart.
- **Storage works like images for now.** `value` is a string: a `data:` URL from an upload, or the link's URL. Audio goes through Dexie, the outbox, sync and `jsonb` the same way images do. A size guard keeps an upload under the backend body limit.
- **Media cards embed only their key.** Base64 must never reach the embedding model or the LLM context.
- **The music card looks like a phone media notification:** icon, title, play/pause, a seek bar you can drag, and current time / duration. It is built on a plain `<audio>` element and needs no library.
- No backward compatibility (pre-production).

## Out of scope, planned for
- **MinIO.** The binary goes to MinIO and the card stores its path. `value` then becomes a path, or an object such as `{ src, title, artist, cover }`. No compat code is needed while we are pre-production. The size guard and the base64 values go away then.
- **Metadata extraction.** A link or file gives its details, e.g. a Spotify link gives the song name, artist and cover. That is server-side work (oEmbed / APIs / ID3 tags). It also replaces the composer's guess of the type from the file extension.
- **Spotify/YouTube playback.** Those links can't play in our `<audio>` player. They will need the provider's embed or an "open in" button.
- **Android lock-screen controls** through the Media Session API (`navigator.mediaSession`).

## Branches
- Feature branch: `feat/media-cards`. It holds these specs.
- Each sub-feature gets its own branch from the feature branch, and a PR **into `feat/media-cards`**, not into `main`.
- When every sub-feature is done, one PR merges `feat/media-cards` into `main`.
