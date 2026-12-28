import { CardType } from '@save-app/contracts';
import { isCardTextTooLong, MAX_CARD_TEXT } from './card-text';

describe('isCardTextTooLong', () => {
  const text = (length: number) => 'ש'.repeat(length);

  it('counts the key and the value together', () => {
    expect(isCardTextTooLong({ cardType: CardType.STORY, key: text(50_000), value: text(MAX_CARD_TEXT - 50_000) })).toBe(false);
    expect(isCardTextTooLong({ cardType: CardType.STORY, key: text(50_000), value: text(MAX_CARD_TEXT - 49_999) })).toBe(true);
    expect(isCardTextTooLong({ cardType: CardType.SUBJECT, key: text(MAX_CARD_TEXT + 1) })).toBe(true);
  });

  it('does not count uploaded media, only its text', () => {
    const file = `data:x;base64,${'A'.repeat(MAX_CARD_TEXT)}`;
    expect(isCardTextTooLong({ cardType: CardType.IMAGE, key: 'Photo', value: file })).toBe(false);
    expect(isCardTextTooLong({ cardType: CardType.AUDIO, key: 'Song', value: { src: file, cover: file, artist: 'Band' } })).toBe(false);
    expect(isCardTextTooLong({ cardType: CardType.AUDIO, key: 'Song', value: { src: file, artist: text(MAX_CARD_TEXT) } })).toBe(true);
    expect(isCardTextTooLong({ cardType: CardType.STORY, key: 'Text', value: file })).toBe(true);
  });
});
