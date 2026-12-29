import { AudioCardValue, CardResponse, CardType } from '@save-app/contracts';

export type CardPreview = { thumb?: string; line: string };
// `?: never` lets a template read `segment.cite` on either kind.
export type Segment =
  | { text: string; cite?: never }
  | { cite: number; text?: never };

export const CARD_GLYPHS: Record<CardType, string> = {
  [CardType.SUBJECT]: '🏷️',
  [CardType.STORY]: '📖',
  [CardType.KEY_VALUE]: '📝',
  [CardType.CHECKBOX]: '☑️',
  [CardType.LINK]: '🔗',
  [CardType.IMAGE]: '🖼️',
  [CardType.AUDIO]: '🎵',
};

/** A one-line summary of a card for a source chip. Never returns an audio `src` (base64). */
export function preview(card: CardResponse): CardPreview {
  const value = card.value;
  if (card.cardType === CardType.IMAGE) {
    return {
      thumb: typeof value === 'string' && value ? value : undefined,
      line: '',
    };
  }
  if (card.cardType === CardType.AUDIO) {
    const audio = (value ?? {}) as Partial<AudioCardValue>;
    return {
      thumb: audio.cover || undefined,
      line: [audio.artist, audio.album].filter(Boolean).join(' · '),
    };
  }
  return { line: typeof value === 'string' ? value : '' };
}

/** An IMAGE or AUDIO card whose picture the server left out (an uploaded file). A linked image has its URL. */
export function lacksThumb(card: CardResponse): boolean {
  const isMedia = card.cardType === CardType.IMAGE || card.cardType === CardType.AUDIO;
  return isMedia && !preview(card).thumb;
}

/** The server's card with only the picture of the local one; its text, id and collection stay the server's. */
export function withLocalThumb(card: CardResponse, local: CardResponse | undefined): CardResponse {
  const thumb = local?.cardType === card.cardType ? preview(local).thumb : undefined;
  if (!thumb || !lacksThumb(card)) return card;
  if (card.cardType === CardType.IMAGE) return { ...card, value: thumb };
  return { ...card, value: { ...(card.value as Partial<AudioCardValue> | null), cover: thumb } };
}

/** Splits an answer into text and `[n]` citations; only 1..cardCount become cites. */
export function segments(text: string, cardCount: number): Segment[] {
  const result: Segment[] = [];
  text.split(/\[(\d+)\]/).forEach((part, i) => {
    // Odd indexes are the captured numbers.
    const n = Number(part);
    if (i % 2 && n >= 1 && n <= cardCount) result.push({ cite: n });
    else {
      const piece = i % 2 ? `[${part}]` : part;
      const last = result[result.length - 1];
      if (last && 'text' in last) last.text += piece;
      else if (piece) result.push({ text: piece });
    }
  });
  return result;
}
