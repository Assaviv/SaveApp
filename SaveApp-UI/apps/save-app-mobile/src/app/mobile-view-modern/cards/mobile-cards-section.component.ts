import { Component, EventEmitter, Input, Output } from '@angular/core';
import { CardResponse } from '@save-app/contracts';
import { CardsViewComponent } from '@save-app/feature-cards';
import { CardComposerComponent } from '@save-app/feature-inputs';
import { SwipeDirective } from '../../touch-gesture/swipe.directive';

@Component({
  selector: 'save-app-mobile-cards-section',
  standalone: true,
  imports: [CardsViewComponent, CardComposerComponent, SwipeDirective],
  templateUrl: './mobile-cards-section.component.html',
  styleUrl: './mobile-cards-section.component.scss',
})
export class MobileCardsSectionComponent {
  @Input() collectionId: string | null = null;
  @Input() cards: CardResponse[] = [];
  @Input() wavesEnabled = false;
  @Output() swipeLeft = new EventEmitter<void>();
  @Output() swipeRight = new EventEmitter<void>();
}
