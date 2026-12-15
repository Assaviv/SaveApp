import { BarItem, ColumnItem } from '@save-app/ui';
import { CardType, CardTypeCount, CollectionStat, DetectedField, FieldItem, HistogramBin, ValueCount, WeekCount } from '@save-app/contracts';

/** Below this many cards in scope the panel says there is too little data (the tiles still show). */
export const MIN_INSIGHT_CARDS = 5;

export const CARD_TYPE_LABELS: Record<CardType, string> = {
  [CardType.SUBJECT]: 'Subject',
  [CardType.STORY]: 'Story',
  [CardType.KEY_VALUE]: 'Key–value',
  [CardType.CHECKBOX]: 'Checkbox',
  [CardType.LINK]: 'Link',
  [CardType.IMAGE]: 'Image',
  [CardType.AUDIO]: 'Audio',
};

const numberFormat = new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 });

export function formatNumber(n: number): string {
  return numberFormat.format(n);
}

/** One bar per type with cards: the count at the tip, its share in the label. */
export function cardMixBars(byType: readonly CardTypeCount[]): BarItem[] {
  const total = byType.reduce((sum, t) => sum + t.count, 0);
  return byType
    .filter((t) => t.count > 0)
    .map((t) => {
      const percent = total > 0 ? Math.round((t.count / total) * 100) : 0;
      return { id: t.cardType, label: `${CARD_TYPE_LABELS[t.cardType]} · ${percent}%`, value: t.count, hint: `${percent}% of cards` };
    });
}

export function collectionBars(stats: readonly CollectionStat[]): BarItem[] {
  return stats.map((c) => ({ id: c.id, label: `${c.emoji} ${c.title}`.trim(), value: c.count }));
}

/** "14 Dec" for the week starting on that Monday (UTC). */
export function weekLabel(weekStart: string): string {
  return new Date(`${weekStart}T00:00:00Z`).toLocaleDateString(undefined, { day: 'numeric', month: 'short', timeZone: 'UTC' });
}

export function weeklyColumns(weekly: readonly WeekCount[]): ColumnItem[] {
  return weekly.map((w) => ({ label: weekLabel(w.weekStart), value: w.count, title: `Week of ${weekLabel(w.weekStart)}` }));
}

/** "1 card" / "3 cards": every count in the fields section is a number of different cards. */
export function cards(count: number): string {
  return count === 1 ? '1 card' : `${count} cards`;
}

export function histogramBars(bins: readonly HistogramBin[]): BarItem[] {
  return bins.map((b, i) => ({
    id: String(i),
    label: b.from === b.to ? formatNumber(b.from) : `${formatNumber(b.from)} – ${formatNumber(b.to)}`,
    value: b.count,
    display: cards(b.count),
  }));
}

/** A word group's cards ("math 100", "English 89"): each bar is that card's number. */
export function itemBars(items: readonly FieldItem[]): BarItem[] {
  return items.map((item, i) => ({ id: `${i}`, label: item.label, value: item.value, display: formatNumber(item.value) }));
}

const valueLabel = (value: string) => (value === '' ? '(empty)' : value);

export function valueBars(values: readonly ValueCount[]): BarItem[] {
  return values.map((v) => ({ id: v.value, label: valueLabel(v.value), value: v.count, display: cards(v.count) }));
}

/** True when no value repeats: bars of 1s say nothing, so the panel lists the values instead. */
export function allDistinct(values: readonly ValueCount[]): boolean {
  return values.every((v) => v.count === 1);
}

export function valueList(values: readonly ValueCount[]): string {
  return values.map((v) => valueLabel(v.value)).join(' · ');
}

/** "120 days ago" for a stale collection's last change. */
export function daysAgo(iso: string | undefined, now = Date.now()): string {
  if (!iso) return '';
  const days = Math.floor((now - new Date(iso).getTime()) / 86_400_000);
  return days === 1 ? '1 day ago' : `${days} days ago`;
}

export function fieldSummary(field: DetectedField): string {
  return `${field.key} · ${cards(field.count)}`;
}
