import { Component, effect, ElementRef, forwardRef, inject, Input, OnChanges, SimpleChanges } from '@angular/core';
import { CdkDragDrop, DragDropModule, moveItemInArray } from '@angular/cdk/drag-drop';
import { CardResponse } from '@save-app/contracts';
import { CollectionsFacade } from '@save-app/data-access';
import { CardActions } from '../card-actions';
import { CommonModule } from '@angular/common';
import { CardComponent } from '../card/card-component';
import { CARD_DROP_HOVER_CLASS, CARD_DROP_TARGET_ATTR, collapse, dropTargetAt, leanToward, suckInto } from './vacuum-drop';
import { CardHighlight } from './card-highlight';

const HIGHLIGHT_CLASS = 'card--highlight';
const HIGHLIGHT_MS = 1500;


@Component({
  selector: 'save-app-cards-view',
  standalone: true,
  imports: [CommonModule, DragDropModule, CardComponent],
  templateUrl: './cards-view.component.html',
  styleUrl: './cards-view.component.scss',
  providers: [{ provide: CardActions, useExisting: forwardRef(() => CardsViewComponent) }],
})
export class CardsViewComponent implements CardActions, OnChanges {
  @Input() collectionId: string | null = null;
  @Input() cards: CardResponse[] = [];
  @Input() enableDragDrop = true;

  private readonly facade = inject(CollectionsFacade);
  /** The collection tile under the pointer while dragging. Only the pointer decides the target. */
  private dropTarget: HTMLElement | null = null;
  /** Ends when the vacuum effect started on release is done (set by releaseCard, read by dropCard). */
  private vacuumDone: Promise<void> | null = null;
  private readonly highlight = inject(CardHighlight);
  private readonly host: ElementRef<HTMLElement> = inject(ElementRef);

  constructor() {
    effect(() => this.showHighlight(this.highlight.id()));
  }

  /** Opening a collection (web and mobile) downloads its cards the first time; later opens do nothing. */
  ngOnChanges(changes: SimpleChanges): void {
    if (changes['collectionId'] && this.collectionId) void this.facade.loadCards(this.collectionId);
    // The highlighted card may arrive only once loadCards is done.
    if (changes['cards']) this.showHighlight(this.highlight.id());
  }

  /** Scrolls to the highlighted card and flashes it, once it is among `cards`, then clears the highlight. */
  private showHighlight(id: string | null): void {
    if (!id || !this.cards.some((card) => card.id === id)) return;
    setTimeout(() => {
      // Runs after the render; the effect and ngOnChanges may both have scheduled this.
      if (this.highlight.id() !== id) return;
      const row = this.host.nativeElement.querySelector<HTMLElement>(`[data-card-id="${id}"]`);
      if (!row) return;
      this.highlight.id.set(null);
      // Instant: a smooth scroll is cancelled by the re-render of a collection switch.
      row.scrollIntoView({ block: 'center' });
      row.classList.remove(HIGHLIGHT_CLASS);
      void row.offsetWidth; // restart the flash on a repeat click
      row.classList.add(HIGHLIGHT_CLASS);
      setTimeout(() => row.classList.remove(HIGHLIGHT_CLASS), HIGHLIGHT_MS);
    });
  }

  update(card: CardResponse): void {
    if (this.collectionId) void this.facade.updateCard(this.collectionId, card);
  }

  remove(cardId: string): void {
    if (this.collectionId) void this.facade.deleteCard(this.collectionId, cardId);
  }

  /** Highlights the collection tile under the pointer (any element with data-card-drop-target) and leans the card at it. */
  trackDropTarget({ x, y }: { x: number; y: number }): void {
    const tile = dropTargetAt(x, y);
    const target = tile && tile.getAttribute(CARD_DROP_TARGET_ATTR) !== this.collectionId ? tile : null;
    if (target === this.dropTarget) return;
    this.dropTarget?.classList.remove(CARD_DROP_HOVER_CLASS);
    target?.classList.add(CARD_DROP_HOVER_CLASS);
    leanToward(target, x);
    this.dropTarget = target;
  }

  /** Runs before CDK animates the preview back: over a tile, the vacuum effect replaces that animation. */
  releaseCard(): void {
    const preview = document.querySelector<HTMLElement>('.cdk-drag-preview');
    if (!this.dropTarget) return;
    if (!preview) {
      this.dropTarget.classList.remove(CARD_DROP_HOVER_CLASS);
      return;
    }
    this.vacuumDone = suckInto(preview, this.dropTarget); // closes the target's lid when the card is in
    preview.classList.add('vacuum-hidden'); // no transition, so CDK removes it at once
  }

  /** Released over a tile → move the card there; otherwise it's a reorder within this list. */
  dropCard(event: CdkDragDrop<CardResponse[], CardResponse[], CardResponse>): void {
    const target = this.dropTarget;
    this.dropTarget = null;
    if (!this.collectionId) return;
    const toId = target?.getAttribute(CARD_DROP_TARGET_ATTR);
    if (toId) {
      const leaving = collapse(event.item.element.nativeElement);
      const fromId = this.collectionId;
      // Move only once the vacuum ends: the move destroys the card's component, and when it is the last of its
      // type Angular removes that component's styles, which the ghost (a DOM copy of the card) still uses.
      const vacuumDone = this.vacuumDone ?? Promise.resolve();
      this.vacuumDone = null;
      vacuumDone
        .then(() => this.facade.moveCard(fromId, toId, event.item.data.id))
        .catch((err) => {
          leaving.cancel(); // show the card again
          console.error('[move] could not move card', err);
        });
      return;
    }
    if (event.previousIndex === event.currentIndex) return;
    void this.facade.reorderCards(
      this.collectionId, this.cards, event.previousIndex, event.currentIndex,
    );
    // CDK drops its transforms now, but the store's new order arrives a few frames later:
    // show it at once so the list doesn't flash the old order. The next emission replaces this copy.
    const reordered = [...this.cards];
    moveItemInArray(reordered, event.previousIndex, event.currentIndex);
    this.cards = reordered;
  }

  trackByCardId(_: number, card: CardResponse): string {
    return card.id;
  }
}