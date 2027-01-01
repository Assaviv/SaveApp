# 05 – Remove base64

## Goal
No card holds file bytes any more, and every special rule for `data:` URLs is gone.

## Implementation

### 1. CollectionsService
- An IMAGE value, or an AUDIO `src` / `cover`, that starts with `data:` gets **400** (`RequestLimits`).
- Remove `CardText.WithoutMedia`. A reference is short text and counts toward the 150,000-character limit like any other.
- Events carry the full value. Remove `valueOmitted` from `contracts/schemas/events.yaml` and `CollectionsEventFactory`.

### 2. Read view
In `read_views.sql`, `cards_v1.value` holds the value of every card type, and `value_without_media` is dropped. In the same PR, switch both readers to `value`:
- `CardSearch.cs` in SearchService.
- The cleanup query in MediaService (02). **If this is missed, cleanup must fail, not find zero files in use.**

`CREATE OR REPLACE VIEW` can't drop a column, so this needs the database reset below.

SearchService's `Embeddings/CardText` keeps its rule that an IMAGE is only its key and an AUDIO its key, artist and album: a reference is useless as search text.

### 3. Client
- `card-text.ts`: remove the `data:` exception.
- `card-preview.ts`: remove `lacksThumb` and `withLocalThumb`, since the server now sends the reference. Keep `getLocalCard` only if something else uses it; ask before removing it.
- Remove the remaining `data:` and `readAsDataURL` code, and the `shortcut:` note about the 20 MB limit in the composer.

### 4. Contracts and docs
- `contracts/schemas/card.yaml`: describe the reference in `CardResponse.value`, `CardRequest` and `AudioCardValue`.
- CLAUDE.md, `contracts/README.md` and the READMEs of CollectionsDB, SearchService and SaveApp-UI.
- CLAUDE.md's "To add a card type" no longer lists the base64 checks. A new media type must be added to the cleanup query instead.

### 5. Reset
Pre-production, so there is no migration. Reset the Postgres, Kafka and SeaweedFS volumes together, and clear the local data in every browser and app.

**Every uploaded image and song is lost.** The user saves what they want to keep, and does the reset.

## Scope Limits
- No conversion of existing base64 cards.
- The breaking change to the event and the view is allowed only because there is no production.

## Dependencies
- 02 and 04.

## Check When Done
- [ ] Tests: a `data:` image, song and cover get 400; a reference and a link are accepted; an event carries the full value.
- [ ] The cleanup tests of 02 pass against the new view, including "a used file is kept".
- [ ] The chat's `cards` event carries references, and its chips show the pictures.
- [ ] No code outside tests mentions `value_without_media`, `valueOmitted`, `WithoutMedia` or `readAsDataURL`.
- [ ] After adding images and songs, no row in `collections.cards` contains `data:`.
- [ ] With 20 songs in a collection, a new device syncs and opens it without a timeout.
- [ ] Maintenance note `03-media-stalls-sync` is marked as solved.
- [ ] Every CI target passes, and `redocly lint` on the contracts. `check-breaking.sh` may report only the changes listed here.
