import { Component, inject, Input, OnInit } from '@angular/core';
import { CardResponse } from '@save-app/contracts';
import { Visibility } from '@save-app/models';
import {
  animate,
  state,
  style,
  transition,
  trigger,
  AnimationEvent,
} from '@angular/animations';
import { CardActions } from '../../card-actions';
import { CardControlsComponent, ToolBoxComponent } from '@save-app/ui';
import { AsyncPipe, NgClass, NgIf, NgStyle } from '@angular/common';
import { CARD_TEXT_TOO_LONG, CollectionsFacade, isCardTextTooLong } from '@save-app/data-access';
import { Observable, of } from 'rxjs';

@Component({
  selector: 'save-app-card-builder',
  standalone: true,
  imports: [AsyncPipe, NgIf, NgClass, NgStyle, CardControlsComponent, ToolBoxComponent],
  templateUrl: './card-builder.component.html',
  styleUrls: ['./card-builder.component.scss'],
  animations: [
    trigger('cardAnimation', [
      state('visible', style({ opacity: 1, transform: 'scale(1)' })),
      state('hidden', style({ opacity: 0, transform: 'scale(0)' })),
      transition('hidden => visible', [animate('0.3s ease-in')]),
      transition('visible => hidden', [animate('0.3s ease-out')]),
    ]),
    trigger('fadeInOut', [
      transition(':enter', [
        style({ opacity: 0 }),
        animate('250ms ease-in', style({ opacity: 1 })),
      ]),
      transition(':leave', [animate('250ms ease-out', style({ opacity: 0 }))]),
    ]),
  ],
})
export class CardBuilderComponent implements OnInit {
  @Input() card!: CardResponse;

  private readonly facade = inject(CollectionsFacade, { optional: true });
  isSynced$!: Observable<boolean>;

  protected readonly actions = inject(CardActions);

  cardState: Visibility = 'hidden';
  isReadOnly = true;
  isToolBoxVisible = false;
  /** Why the last save was refused, or ''. */
  error = '';
  private deleting = false;

  ngOnInit(): void {
    this.isSynced$ = this.facade?.cardSynced$(this.card.id) ?? of(false);
    setTimeout(() => (this.cardState = 'visible'), 0);
  }

  delete(): void {
    this.deleting = true;
    this.cardState = 'hidden'; // the actual removal happens in onAnimationDone
  }

  onAnimationDone(event: AnimationEvent): void {
    if (this.deleting && event.toState === 'hidden') {
      this.actions.remove(this.card.id);
    }
  }

  edit(): void {
    if (!this.isReadOnly && !this.save()) return; // stays open, so the text can be shortened
    this.isReadOnly = !this.isReadOnly;
  }

  /** False, with a message, when an edit made the text too long: the server would refuse it and block the outbox. */
  private save(): boolean {
    this.error = isCardTextTooLong(this.card) ? CARD_TEXT_TOO_LONG : '';
    if (this.error) return false;
    this.actions.update(this.card);
    return true;
  }

  toolBox(): void {
    this.isToolBoxVisible = !this.isToolBoxVisible;
  }

  archiveCard() {
    this.card.isArchived = !this.card.isArchived;
    this.save();
  }

  shareCard() {
    const subject = encodeURIComponent(this.card.key);
    const body = encodeURIComponent(`${this.card.value}`);
    window.location.href = `mailto:?subject=${subject}&body=${body}`;
  }

  toggleFavorite() {
    this.card.isFavorite = !this.card.isFavorite;
    this.save();
  }

  copyCard() {
    let copyCard = `${this.card.key}`;

    if (this.card.value) {
      copyCard += `: ${this.card.value}`;
    }

    navigator.clipboard.writeText(copyCard);
  }
}
