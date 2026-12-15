import { CardResponse, CollectionMetadataResponse } from '@save-app/contracts';

export const MAX_COLLECTION_RESULTS = 5;
export const MAX_CARD_RESULTS = 8;

export type SearchResults = {
  collections: CollectionMetadataResponse[];
  cards: CardResponse[];
};

/**
 * Case-insensitive substring match on collection titles/descriptions and card keys plus `cardText`
 * (the caller's readable text of a card; it must never return base64 media).
 */
export function matchAll(
  query: string,
  collections: CollectionMetadataResponse[],
  cards: CardResponse[],
  cardText: (card: CardResponse) => string,
): SearchResults {
  const q = query.trim().toLowerCase();
  if (!q) return { collections: [], cards: [] };
  const has = (...texts: (string | null | undefined)[]) =>
    texts.some((t) => t?.toLowerCase().includes(q));

  return {
    collections: collections
      .filter((c) => has(c.title, c.description))
      .slice(0, MAX_COLLECTION_RESULTS),
    cards: cards
      .filter((c) => has(c.key, cardText(c)))
      .slice(0, MAX_CARD_RESULTS),
  };
}
