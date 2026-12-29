import { CardRequest, CardType } from '@save-app/contracts';

/**
 * The most text a card may hold: key plus value, base64 media not counted. The server refuses more with a 400,
 * which would block the outbox, so check before saving. Same value as CardText.cs and ShareReceiverActivity.java.
 */
export const MAX_CARD_TEXT = 150_000;

export const CARD_TEXT_TOO_LONG = `That text is too long. A card holds up to ${MAX_CARD_TEXT.toLocaleString('en-US')} characters.`;

export function isCardTextTooLong(card: Pick<CardRequest, 'cardType' | 'key' | 'value'>): boolean {
  return card.key.length + valueLength(card.cardType, card.value) > MAX_CARD_TEXT;
}

/** The card without blank lines or spaces around its key and text value; newlines inside them stay. */
export function trimCardText<T extends Pick<CardRequest, 'key' | 'value'>>(card: T): T {
  const trimmed = { ...card, key: card.key.trim() };
  if (typeof card.value === 'string') trimmed.value = card.value.trim();
  return trimmed;
}

function valueLength(type: CardType, value: unknown): number {
  if (value === undefined || value === null) return 0;
  if (typeof value === 'string') return type === CardType.IMAGE && isDataUrl(value) ? 0 : value.length;
  if (type !== CardType.AUDIO) return JSON.stringify(value).length;
  return JSON.stringify(value, (field, v) =>
    (field === 'src' || field === 'cover') && isDataUrl(v) ? undefined : v).length;
}

function isDataUrl(value: unknown): boolean {
  return typeof value === 'string' && value.startsWith('data:');
}
