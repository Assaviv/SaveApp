# 01 – Chat panel redesign (client)

## Goal
Redesign the RAG chat panel. The changes:
- a slim top bar
- the greeting as the first bot message, with suggestion chips
- compact source chips below the answer, with no base64
- clickable citation badges
- typing dots while loading

Both apps get it, since they share `VectorSearchComponent`. The component also gains a focus method and an `openCard` output for 02.

## Implementation
All in `SaveApp-UI/libs/feature-chat/src/lib/vector-search/` unless noted.
1. **Slim bar.** It replaces `chat__header` and shows a `✨` on the left (`aria-hidden`). On the right is a ↺ **New chat** icon button (`aria-label="New chat"`), shown only when `messages.length`.
   - `newChat()` clears `messages` and `draft`. It is disabled while `loading`, because a reset during a stream would let the stream write into a dropped message.
   - Remove the old header, the robot avatar on every message, and the `chat__empty` text.
   - Move the template to `@if` / `@for`.
2. **Greeting.** The first bot bubble is always "What do you want to remember?". The template renders it; it is not stored in `messages`, so New chat needs no code for it.
   - Under it go 3 static suggestion chips: "What songs did I save?", "Show my latest notes", "What's in my inbox?".
   - `ask(text)` sets `draft` and calls `sendMessage()`.
   - Show the chips only while `messages.length === 0`.
3. **Loading bubble.** Animated ••• dots (CSS only) followed by `loadingStatus`. The text changes from "Searching your memories…" to "Writing answer…" on the `cards` event, as the two statuses do today.
4. **Sources below the answer.** After the answer text comes a small "Sources" label and one chip per card. A chip is a `<button>` with `id="src-{messageIndex}-{n}"`. It holds:
   - `n`
   - a type glyph (an emoji map by `CardType`)
   - the key (bold, one line)
   - a preview line
   - an optional square thumbnail

   Long text is cut to one line with CSS ellipsis.

   The preview comes from a new pure function `preview(card): { thumb?: string; line: string }` in `card-preview.ts`:
   - `IMAGE`: `thumb` = the value (a data URL or link), `line` = `''`.
   - `AUDIO` (`AudioCardValue`): `thumb` = `cover`, `line` = `artist · album` (only the parts that exist). **Never `src`.**
   - Others: a string value gives `line` = the value. An object or empty value gives `''`.

   Delete `formatCardValue`. The thumbnail is set as a `background-image` with `url("…")`, as `ImageCardComponent` does. Keep the 3-card cap (`cards.slice(0, 3)`).
5. **Citation badges.** `segments(text, cardCount): ({ text: string } | { cite: number })[]` splits on `/\[(\d+)\]/`. Put it in `card-preview.ts` or a tiny `citations.ts`.
   - A number from 1 to `cardCount` becomes `{ cite }`.
   - Any other number stays as text.

   In the template, `{ cite }` renders as a small pill `<button>` (`aria-label="Source n"`). A click calls `flashSource(messageIndex, n)`, which runs `scrollIntoView({ block: 'nearest', behavior: 'smooth' })` on the chip and toggles a `chat-source--flash` class (about 1.2 s).
   - Mapping: `OllamaCardAnswerService` numbers prompt cards `[i+1]` in the order of the `cards` event (`CollectionsDB/Services/Llm/OllamaCardAnswerService.cs:124`).
   - Text arrives token by token, so a half-received `[1` stays text until its `]` arrives. That is fine: it re-renders.
6. **`@Output() openCard = new EventEmitter<CardResponse>()`**, emitted on a source chip click. The chat doesn't navigate itself: 02 wires up the hosts.
7. **`focusInput()`**: a public method that focuses the textarea, reached by `@ViewChild('input')`. Hosts call it; 02 calls it on desktop only. `sendMessage` keeps disabling the textarea while loading.
8. **SCSS.**
   - Use only the existing `--app-*` variables, with `color-mix(in srgb, var(--app-text) N%, transparent)` for borders and muted text, and rem units.
   - Bubbles take the full width (no avatar column).
   - Add `@keyframes` for the flash and the typing dots.
   - Remove `.chat__header`, `.chat__bot-avatar`, `.chat-message-row__avatar` and `.chat-result-card`.
9. **Mobile host** (`SaveApp-UI/apps/save-app-mobile/src/app/mobile-view-modern/`):
   - In `mobile-view-modern.component.scss` (~line 148), remove the `.content--search .search-panel ::ng-deep .chat__header { display: none; }` override.
   - In the `.html` file, don't render `save-app-mobile-section-heading` when `activeSection === 'search'`. The new bar is the heading.

## Scope Limits
- No backend or contract change. The SSE parsing in `streamSearch` / `handleSseEvent` is unchanged.
- No in-chat audio player and no full-size image preview.
- The suggestions are a static list.
- No new packages.
- Navigation to the card is in 02.

## Dependencies
- None.

## Check When Done
- [ ] `card-preview.spec.ts` covers:
  - IMAGE gives a `thumb` and an empty `line`.
  - AUDIO gives `artist · album` and the cover, and the output never contains `src` or `base64`.
  - AUDIO with no tags gives `''`.
  - KEY_VALUE gives its string.
  - An object value gives `''`.
- [ ] `segments` spec covers:
  - `"a [1] b [2]"` with 2 cards gives text, cite, text, cite.
  - `[5]` with 3 cards stays text.
  - Text with no citations gives one text segment.
- [ ] `vector-search.component.spec.ts` / `vector-search.stream.spec.ts` are updated:
  - There is no header text.
  - The greeting and chips show when the chat is empty.
  - `ask()` sends.
  - `newChat()` clears.
  - A chip click emits `openCard`.
- [ ] `npx nx test feature-chat` and `npx nx lint feature-chat` pass.
- [ ] `aspire run`, web:
  - The bar shows ✨, and New chat appears after the first question.
  - The greeting chips send.
  - A music question shows a source chip with its cover and artist, and no base64.
  - Clicking `[2]` flashes chip 2.
  - The dots show while loading.
- [ ] Mobile: the Search tab shows the new bar and no "Search" heading.
- [ ] CLAUDE.md (`feature-chat` bullet: compact sources, citation badges, the `openCard` output, `focusInput`) and `SaveApp-UI/README.md` are updated.
