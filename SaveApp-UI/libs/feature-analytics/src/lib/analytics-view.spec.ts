import { CardType, FieldKind } from '@save-app/contracts';
import {
  allDistinct, cardMixBars, cards, daysAgo, fieldSummary, histogramBars, itemBars, valueBars, valueList, weekLabel, weeklyColumns,
} from './analytics-view';

describe('analytics view helpers', () => {
  it('turns the type counts into bars with each share in the label, skipping empty types', () => {
    const bars = cardMixBars([
      { cardType: CardType.STORY, count: 3 },
      { cardType: CardType.KEY_VALUE, count: 1 },
      { cardType: CardType.AUDIO, count: 0 },
    ]);

    expect(bars.map((b) => [b.label, b.value])).toEqual([['Story · 75%', 3], ['Key–value · 25%', 1]]);
  });

  it('labels weeks by their Monday, in UTC', () => {
    expect(weekLabel('2026-12-14')).toBe(new Date(Date.UTC(2026, 11, 14)).toLocaleDateString(undefined, { day: 'numeric', month: 'short', timeZone: 'UTC' }));
    expect(weeklyColumns([{ weekStart: '2026-12-14', count: 4 }])[0]).toMatchObject({ value: 4, title: `Week of ${weekLabel('2026-12-14')}` });
  });

  it('labels histogram bins as ranges, and a one-value bin as that value', () => {
    expect(histogramBars([{ from: 10, to: 18, count: 2 }, { from: 5, to: 5, count: 4 }]).map((b) => b.label)).toEqual(['10 – 18', '5']);
  });

  it('shows an empty categorical value as (empty)', () => {
    expect(valueBars([{ value: '', count: 2 }, { value: 'done', count: 1 }]).map((b) => b.label)).toEqual(['(empty)', 'done']);
  });

  it('says what every field count counts: different cards', () => {
    expect([cards(1), cards(3)]).toEqual(['1 card', '3 cards']);
    expect(fieldSummary({ key: 'Pet', count: 4, kind: FieldKind.OTHER })).toBe('Pet · 4 cards');
    expect(valueBars([{ value: 'dog', count: 2 }]).map((b) => b.display)).toEqual(['2 cards']);
    expect(histogramBars([{ from: 1, to: 2, count: 1 }]).map((b) => b.display)).toEqual(['1 card']);
  });

  it('shows each card of a word group with its own number', () => {
    expect(itemBars([{ label: 'math', value: 100 }, { label: 'English', value: 89.5 }]).map((b) => [b.label, b.value, b.display]))
      .toEqual([['math', 100, '100'], ['English', 89.5, '89.5']]);
  });

  it('lists the values when none repeats', () => {
    const unique = [{ value: 'cow', count: 1 }, { value: '', count: 1 }];
    expect(allDistinct(unique)).toBe(true);
    expect(valueList(unique)).toBe('cow · (empty)');
    expect(allDistinct([{ value: 'dog', count: 2 }, { value: 'cat', count: 1 }])).toBe(false);
  });

  it('says how long ago a collection last changed', () => {
    const now = Date.UTC(2026, 11, 15);
    expect(daysAgo(new Date(now - 120 * 86_400_000).toISOString(), now)).toBe('120 days ago');
    expect(daysAgo(new Date(now - 86_400_000).toISOString(), now)).toBe('1 day ago');
    expect(daysAgo(undefined, now)).toBe('');
  });
});
