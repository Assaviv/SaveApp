import {
  AfterViewInit,
  Component,
  ComponentRef,
  OnChanges,
  ViewChild,
  ViewContainerRef,
} from '@angular/core';
import { cardToComponentMap } from '../registry/card-registry';
import { CardBuilderComponent } from './card-builder-component/card-builder-component';

@Component({
  selector: 'save-app-card',
  standalone: true,
  template: '<ng-container #cardContainer></ng-container>',
})
export class CardComponent
  extends CardBuilderComponent
  implements AfterViewInit, OnChanges
{
  @ViewChild('cardContainer', { read: ViewContainerRef })
  childCard!: ViewContainerRef;
  cardBuilderComponent?: ComponentRef<CardBuilderComponent>;

  ngAfterViewInit(): void {
    const component = cardToComponentMap.get(this.card.cardType);

    if (component === undefined) return;

    this.cardBuilderComponent = this.childCard.createComponent(component);
    this.cardBuilderComponent.setInput('card', this.card);
    this.cardBuilderComponent.changeDetectorRef.detectChanges();
  }

  // The list keeps this component per card id, so a newer copy (e.g. from sync) must reach the child.
  ngOnChanges(): void {
    this.cardBuilderComponent?.setInput('card', this.card);
  }
}
