import { CardResponse } from '@save-app/contracts';

export abstract class CardActions {
  abstract update(card: CardResponse): void;
  abstract remove(cardId: string): void;
}
