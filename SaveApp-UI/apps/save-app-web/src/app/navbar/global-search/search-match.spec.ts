import {
  CardResponse,
  CardType,
  CollectionKind,
  CollectionMetadataResponse,
} from '@save-app/contracts';
import { MAX_CARD_RESULTS, matchAll } from './search-match';

const collection = (
  id: string,
  title: string,
  description = '',
): CollectionMetadataResponse => ({
  id,
  title,
  description,
  emoji: '',
  kind: CollectionKind.NORMAL,
  version: 1,
  ordinal: 1,
});

const text = (c: CardResponse) => (typeof c.value === 'string' ? c.value : '');

const card = (
  id: string,
  key: string,
  value: unknown,
  cardType = CardType.KEY_VALUE,
): CardResponse =>
  ({
    id,
    key,
    value,
    cardType,
    collectionId: 'c1',
    rank: 'a0',
    version: 1,
  }) as CardResponse;

describe('matchAll', () => {
  it('matches collection titles and descriptions, ignoring case', () => {
    const r = matchAll(
      'RECIPE',
      [
        collection('1', 'Recipes'),
        collection('2', 'Books', 'recipe ideas'),
        collection('3', 'Music'),
      ],
      [],
      text,
    );
    expect(r.collections.map((c) => c.id)).toEqual(['1', '2']);
  });

  it('matches card keys and text values', () => {
    const r = matchAll(
      'pasta',
      [],
      [
        card('a', 'Pasta', 'boil'),
        card('b', 'Dinner', 'pasta bake'),
        card('c', 'Tea', 'green'),
      ],
      text,
    );
    expect(r.cards.map((c) => c.id)).toEqual(['a', 'b']);
  });

  it('matches card text only through cardText', () => {
    const r = matchAll(
      'base64',
      [],
      [card('i', 'Photo', 'data:image/png;base64,AAAA', CardType.IMAGE)],
      () => '',
    );
    expect(r.cards).toEqual([]);
  });

  it('returns nothing for a blank query and caps the card list', () => {
    expect(
      matchAll('  ', [collection('1', 'x')], [card('a', 'x', '')], text),
    ).toEqual({ collections: [], cards: [] });
    const many = Array.from({ length: 20 }, (_, i) =>
      card(String(i), 'note', ''),
    );
    expect(matchAll('note', [], many, text).cards).toHaveLength(
      MAX_CARD_RESULTS,
    );
  });
});
