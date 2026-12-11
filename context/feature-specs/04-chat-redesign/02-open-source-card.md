# 02 – Open a source card (client)

## Goal
Clicking a source chip in the chat opens that card where it lives:
- The card's collection is selected.
- The card scrolls into view and flashes briefly.
- On desktop the chat stays open, and the main area shows the collection.
- On mobile the app switches to the Cards section.

Desktop also focuses the chat input when the search side panel opens.

## Implementation
1. `SaveApp-UI/libs/feature-cards/src/lib/cards-view/card-highlight.ts`: `@Injectable({ providedIn: 'root' }) export class CardHighlight { readonly id = signal<string | null>(null); }`. Export it from `libs/feature-cards/src/index.ts`.
2. `cards-view.component.html`: add `[attr.data-card-id]="card.id"` to each `.dragable` row.
3. `CardsViewComponent` (`cards-view.component.ts`):
   - When `CardHighlight.id()` is set and that id is among `cards`, wait for the render (`afterNextRender` / `setTimeout`).
   - Then find `[data-card-id="…"]` in the host element, call `scrollIntoView({ block: 'center', behavior: 'smooth' })`, and add `card--highlight` for about 1.5 s.
   - Then set the signal back to `null`.
   - Run the check both when the signal changes and in `ngOnChanges` for `cards`, so it works when the collection's cards are still loading on open (`loadCards`).
   - An id that never shows up (the card was deleted) stays set until the next highlight. That is harmless, because ids are unique.
   - Add a short `@keyframes` outline/glow to `cards-view.component.scss` for `.card--highlight`.
4. **Web**, `SaveApp-UI/apps/save-app-web/src/app/desktop-view-modern/desktop-view-modern.component.{html,ts}`:
   - `<save-app-vector-search #chat … (openCard)="openCard($event)" />`.
   - `openCard(card)`: `selection.select(card.collectionId)` and `cardHighlight.id.set(card.id)`. The chat panel stays active.
   - `setSidePanel(id)`: when `id === 'search'`, call `chat.focusInput()` after the panel stops being `display:none` (`setTimeout`). The chat stays mounted, so this hook runs each time the panel opens.
5. **Mobile**, `SaveApp-UI/apps/save-app-mobile/src/app/mobile-view-modern/mobile-view-modern.component.{html,ts}`:
   - `(openCard)="openCard($event)"`, which runs `selection.select(card.collectionId)`, then `cardHighlight.id.set(card.id)`, then `setSection('cards')`.
   - Never call `focusInput()`.

## Scope Limits
- The card isn't opened in edit mode, and no other card type component changes.
- A card in a collection that is no longer visible relies on `CollectionSelection`'s fallback (the first collection). The highlight then simply doesn't fire.
- `feature-chat` imports neither `feature-collections` nor `feature-cards`; only the hosts do.

## Dependencies
- 01 (the `openCard` output and `focusInput()`).

## Check When Done
- [ ] `cards-view.component.spec.ts`:
  - Setting `CardHighlight.id` to a rendered card's id calls `scrollIntoView`, adds `card--highlight`, and then clears the id.
  - An id that isn't rendered does nothing until `cards` contains it.
- [ ] `npx nx test feature-cards` and `npx nx lint feature-cards` pass.
- [ ] `aspire run`, web:
  - Opening the search panel puts the cursor in the input.
  - Clicking a source from another collection switches the main area to it. The card scrolls into view and flashes, and the chat stays open.
- [ ] Mobile (`nx serve save-app-mobile` and Android):
  - Opening the Search tab doesn't open the keyboard.
  - Tapping a source switches to Cards in the right collection, and the card flashes.
- [ ] CLAUDE.md (the `feature-cards` / `feature-chat` bullets: `CardHighlight`, the hosts wiring `openCard`) and `SaveApp-UI/README.md` are updated.
