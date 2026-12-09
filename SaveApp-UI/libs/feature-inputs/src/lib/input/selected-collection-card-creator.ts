import { inject, Injectable } from '@angular/core';
import { CollectionsFacade } from '@save-app/data-access';
import { CardCreator } from './card-creator';
import { CollectionSelection } from '@save-app/feature-collections';
import { CardRequest } from '@save-app/contracts';

@Injectable({ providedIn: 'root' })
export class SelectedCollectionCardCreator extends CardCreator {
  private readonly facade = inject(CollectionsFacade);
  private readonly selection = inject(CollectionSelection);

  create(draft: CardRequest): void {
    const id = this.selection.selectedId();
    if (id) void this.facade.createCard(id, draft);
  }
}
