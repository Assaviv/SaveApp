import { CardType, components } from './api.generated';

/** Generated from `contracts/schemas/card.yaml`. Travels as its name. */
export { CardType };

type CardResponse = components['schemas']['CardResponse'];

/** A card as the UI and the local store hold it: the wire card without its `collectionId`, and fields the server sets optional. */
export type Card = Pick<CardResponse, 'id' | 'key' | 'cardType'> &
  Partial<Pick<CardResponse, 'value' | 'isFavorite' | 'isArchived' | 'rank' | 'version'>>;

export type CardDraft = Omit<Card, 'id'>;
