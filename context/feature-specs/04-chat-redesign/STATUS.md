# 04 – Chat redesign — status

| # | Sub-feature | Layer | Depends on | Status | PR |
|---|---|---|---|---|---|
| 01 | [Chat panel redesign](01-chat-panel.md) | Client (`libs/feature-chat/`, mobile host styles) + RAG `cards` fix | – | ✅ Done | [#74](https://github.com/Assaviv/SaveApp/pull/74) |
| 02 | [Open a source card](02-open-source-card.md) | Client (`libs/feature-cards/` + both apps) | 01 (the `openCard` output) | ✅ Done | [#75](https://github.com/Assaviv/SaveApp/pull/75) |

Legend: ⬜ Not started · 🟨 In progress / in review · ✅ Done · ⏸ Deferred

## Key decisions
- **Sources sit below the answer, as compact chips.** Each chip shows the number, a type glyph, the key, and a one-line preview. IMAGE shows a thumbnail, AUDIO shows its cover and `artist · album`. Base64 is never printed. Today the chat prints `JSON.stringify(card.value)`.
- **Citations become badges.** Each `[n]` in the answer is a clickable pill. A click scrolls to source chip n and flashes it. The backend numbers cards `[i+1]` in the order of the `cards` event, so n maps to `cards[n-1]`.
- **No in-chat playback.** Clicking a chip opens the card in its collection: the app selects the collection, scrolls to the card and flashes it. On desktop the chat stays open. On mobile the app switches to the Cards section.
- **The top bar is slim.** It shows ✨ on the left and a **+** New chat button on the right (always shown, disabled while empty or streaming), with no title. The old "Ask your collections" header and robot avatar are removed.
- **The greeting is the first bot message:** "What do you want to remember?", with 3 static suggestion chips under it.
- **Messages have no avatars,** so bubbles use the full width of the narrow panel.
- **While loading,** the chat shows typing dots with a status line ("Searching your memories…", then "Writing answer…").
- **Auto-focus is desktop only.** The input gets focus when the search side panel opens. Mobile doesn't auto-focus, so the keyboard doesn't open by itself.
- **Mobile shows the same bar.** Its "Search" section heading and the `.chat__header` override are removed.
- **The chat stays free of other features.** It emits `openCard`, and each host wires it to `CollectionSelection` and `CardHighlight`. `feature-chat` never imports `feature-collections` or `feature-cards`.

## Out of scope, planned for
- A designed image for the bar, replacing the ✨ emoji.
- Suggestion chips built from the user's own collections, e.g. "What's in Music?".
- Playing audio and previewing images full size inside the chat.
- Keeping the conversation across reloads.

## Branches
- Feature branch: `feat/chat-redesign`. It holds these specs.
- Each sub-feature gets its own branch from the feature branch, and a PR **into `feat/chat-redesign`**, not into `main`.
- When every sub-feature is done, one PR merges `feat/chat-redesign` into `main`.
