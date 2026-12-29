import { CardResponse, CardType } from '@save-app/contracts';
import { lacksThumb, preview, segments, withLocalThumb } from './card-preview';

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

describe('lacksThumb', () => {
  it('is true only for an IMAGE without a value and an AUDIO without a cover', () => {
    expect(lacksThumb(card(CardType.IMAGE, null))).toBe(true);
    expect(lacksThumb(card(CardType.AUDIO, null))).toBe(true);
    expect(lacksThumb(card(CardType.AUDIO, { artist: 'Nina' }))).toBe(true);

    expect(lacksThumb(card(CardType.IMAGE, 'https://x.test/a.png'))).toBe(false);
    expect(lacksThumb(card(CardType.AUDIO, { cover: 'https://x.test/c.jpg' }))).toBe(false);
    expect(lacksThumb(card(CardType.KEY_VALUE, null))).toBe(false);
  });
});

describe('withLocalThumb', () => {
  const local = (cardType: CardType, value: unknown): CardResponse => ({
    ...card(cardType, value),
    key: 'Local key',
    collectionId: 'local-col',
  });

  it('takes only the picture of an uploaded IMAGE', () => {
    const server = card(CardType.IMAGE, null);
    const png = 'data:image/png;base64,AA';
    expect(withLocalThumb(server, local(CardType.IMAGE, png))).toEqual({
      ...server,
      value: png,
    });
  });

  it("takes only an AUDIO's cover: the tags stay the server's and src is never copied", () => {
    const server = card(CardType.AUDIO, { artist: 'Nina', album: 'Blue' });
    const merged = withLocalThumb(
      server,
      local(CardType.AUDIO, {
        src: 'data:audio/mpeg;base64,SECRET',
        artist: 'Old',
        cover: 'data:image/png;base64,AA',
      }),
    );
    expect(merged).toEqual({
      ...server,
      value: {
        artist: 'Nina',
        album: 'Blue',
        cover: 'data:image/png;base64,AA',
      },
    });
  });

  it('keeps the card as it is without a usable local picture', () => {
    const server = card(CardType.IMAGE, null);
    expect(withLocalThumb(server, undefined)).toBe(server);
    expect(withLocalThumb(server, local(CardType.IMAGE, null))).toBe(server);
    expect(
      withLocalThumb(server, local(CardType.AUDIO, { cover: 'x' })),
    ).toBe(server);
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
