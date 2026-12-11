import { CardResponse, CardType } from '@save-app/contracts';
import { preview, segments } from './card-preview';

const card = (cardType: CardType, value: unknown): CardResponse => ({
  id: 'c1',
  key: 'Key',
  value,
  cardType,
  collectionId: 'col',
  isFavorite: false,
  isArchived: false,
  rank: 'a0',
  version: 1,
});

describe('preview', () => {
  it('gives an IMAGE its value as a thumbnail and no line', () => {
    expect(preview(card(CardType.IMAGE, 'data:image/png;base64,AA'))).toEqual({
      thumb: 'data:image/png;base64,AA',
      line: '',
    });
  });

  it('gives AUDIO its cover and artist · album, never its src', () => {
    const result = preview(
      card(CardType.AUDIO, {
        src: 'data:audio/mpeg;base64,SECRET',
        artist: 'Nina',
        album: 'Blue',
        cover: 'https://x.test/cover.jpg',
      }),
    );
    expect(result).toEqual({
      thumb: 'https://x.test/cover.jpg',
      line: 'Nina · Blue',
    });
    expect(JSON.stringify(result)).not.toContain('SECRET');
    expect(JSON.stringify(result)).not.toContain('base64');
  });

  it('gives AUDIO with no tags an empty line', () => {
    expect(
      preview(card(CardType.AUDIO, { src: 'data:audio/mpeg;base64,AA' })),
    ).toEqual({
      thumb: undefined,
      line: '',
    });
  });

  it('gives KEY_VALUE its string value', () => {
    expect(preview(card(CardType.KEY_VALUE, 'Blue'))).toEqual({ line: 'Blue' });
  });

  it('gives an object or empty value an empty line', () => {
    expect(preview(card(CardType.KEY_VALUE, { a: 1 }))).toEqual({ line: '' });
    expect(preview(card(CardType.STORY, null))).toEqual({ line: '' });
  });
});

describe('segments', () => {
  it('turns in-range citations into cites', () => {
    expect(segments('a [1] b [2]', 2)).toEqual([
      { text: 'a ' },
      { cite: 1 },
      { text: ' b ' },
      { cite: 2 },
    ]);
  });

  it('keeps out-of-range numbers as text', () => {
    expect(segments('see [5] and [0]', 3)).toEqual([
      { text: 'see [5] and [0]' },
    ]);
  });

  it('gives text with no citations one segment', () => {
    expect(segments('just text', 3)).toEqual([{ text: 'just text' }]);
  });
});
