import { CardType } from '@save-app/contracts';
import { cardMixBars, daysAgo, histogramBars, valueBars, weekLabel, weeklyColumns } from './analytics-view';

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

  it('says how long ago a collection last changed', () => {
    const now = Date.UTC(2026, 11, 15);
    expect(daysAgo(new Date(now - 120 * 86_400_000).toISOString(), now)).toBe('120 days ago');
    expect(daysAgo(new Date(now - 86_400_000).toISOString(), now)).toBe('1 day ago');
    expect(daysAgo(undefined, now)).toBe('');
  });
});
