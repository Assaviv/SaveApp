import { CardType } from '@save-app/contracts';
import { isCardTextTooLong, MAX_CARD_TEXT, trimCardText } from './card-text';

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

describe('trimCardText', () => {
  it('trims the ends of the key and value, and keeps the newlines inside', () => {
    expect(trimCardText({ key: '\n\nMilk\nEggs\n', value: '\nLine 1\n\nLine 2\n ' }))
      .toEqual({ key: 'Milk\nEggs', value: 'Line 1\n\nLine 2' });
  });

  it('leaves a value that is not text as it is', () => {
    const audio = { src: 'data:x' };
    expect(trimCardText({ key: 'Song', value: audio }).value).toBe(audio);
    expect(trimCardText({ key: 'Done', value: true }).value).toBe(true);
    expect(trimCardText({ key: 'Note' })).toEqual({ key: 'Note' });
  });
});
