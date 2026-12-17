import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { BehaviorSubject, of, Subject } from 'rxjs';
import { AnalyticsOverviewResponse, CardType, CollectionKind, CollectionMetadataResponse, FieldKind } from '@save-app/contracts';
import { CollectionsFacade, SYNC_ACTIVE } from '@save-app/data-access';
import { CollectionSelection } from '@save-app/feature-collections';
import { AnalyticsService } from '../analytics.service';
import { AnalyticsComponent } from './analytics.component';

const collection = (id: string, title: string): CollectionMetadataResponse => ({
  id, title, description: '', emoji: '📚', kind: CollectionKind.NORMAL, version: 1, ordinal: 1,
});

const overview = (over: Partial<AnalyticsOverviewResponse> = {}): AnalyticsOverviewResponse => ({
  totals: { cards: 11, collections: 2, favorites: 1, archived: 0 },
  byType: [{ cardType: CardType.KEY_VALUE, count: 6 }, { cardType: CardType.CHECKBOX, count: 5 }],
  topCollections: [{ id: 'games', title: 'Games', emoji: '🎮', count: 11 }],
  weekly: Array.from({ length: 12 }, (_, i) => ({ weekStart: `2026-10-${String(i + 1).padStart(2, '0')}`, count: i === 11 ? 11 : 0 })),
  activeCollections: [{ id: 'games', title: 'Games', emoji: '🎮', count: 11 }],
  staleCollections: [],
  checklists: [{ collectionId: 'games', title: 'Games', done: 2, total: 5 }],
  fields: [
    {
      key: 'Score', count: 6, kind: FieldKind.NUMERIC,
      numeric: { min: 10, avg: 30, max: 50, nonNumeric: 1, bins: [{ from: 10, to: 50, count: 5 }] },
    },
    { key: 'Status', count: 3, kind: FieldKind.CATEGORICAL, values: [{ value: 'done', count: 2 }, { value: 'todo', count: 1 }] },
    {
      key: 'Grades in …', count: 3, kind: FieldKind.NUMERIC,
      numeric: { min: 76, avg: 88.3, max: 100, nonNumeric: 0, bins: [{ from: 76, to: 100, count: 3 }] },
      items: [{ label: 'math', value: 100 }, { label: 'English', value: 89 }, { label: 'history', value: 76 }],
    },
    {
      key: 'Animals', count: 3, kind: FieldKind.CATEGORICAL,
      values: [{ value: 'cow', count: 1 }, { value: 'dogs', count: 1 }, { value: 'pigs', count: 1 }],
    },
  ],
  ...over,
});

describe('AnalyticsComponent', () => {
  let fixture: ComponentFixture<AnalyticsComponent>;
  let active: BehaviorSubject<boolean>;
  let api: { overview: jest.Mock };
  const selectedId = signal<string | null>('books');
  const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';
  const button = (label: string) =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find((b) => b.textContent?.trim() === label) as HTMLButtonElement;

  // toObservable emits in an effect during change detection; the loaded state renders on the next pass.
  function render(): void {
    fixture.detectChanges();
    fixture.detectChanges();
  }

  function create(response: unknown = of(overview())): void {
    api = { overview: jest.fn().mockReturnValue(response) };
    active = new BehaviorSubject(true);
    TestBed.configureTestingModule({
      imports: [AnalyticsComponent],
      providers: [
        { provide: AnalyticsService, useValue: api },
        { provide: SYNC_ACTIVE, useValue: active },
        { provide: CollectionSelection, useValue: { selectedId } },
        { provide: CollectionsFacade, useValue: { collectionList$: of([collection('games', 'Games'), collection('books', 'Books')]) } },
      ],
    });
    fixture = TestBed.createComponent(AnalyticsComponent);
    render();
  }

  it('loads all collections on open and shows every section', () => {
    create();

    expect(api.overview).toHaveBeenCalledWith(null);
    for (const part of ['Cards11', 'Collections2', 'Favorites1', 'Archived0', 'Top collections', 'Card mix', 'Key–value · 55%',
      'Cards added per week', 'Most active this month', 'Checklists', '2 / 5', 'Score · 6 cards', 'min 10 · avg 30 · max 50',
      '1 value is not a number', 'Status · 3 cards', 'Includes synced changes only']) {
      expect(text().replace(/\s+/g, ' ').replace(/(Cards|Collections|Favorites|Archived) (\d)/g, '$1$2')).toContain(part);
    }
    expect(text()).not.toContain('Add a few more cards');
  });

  it('counts repeated values in cards, and lists the values when none repeats', () => {
    create();

    const fields = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.field'));
    const status = fields.find((f) => f.textContent?.includes('Status')) as HTMLElement;
    const animals = fields.find((f) => f.textContent?.includes('Animals')) as HTMLElement;
    expect(status.querySelector('save-app-bar-list')?.textContent).toContain('2 cards');
    expect(animals.querySelector('save-app-bar-list')).toBeNull();
    expect(animals.querySelector('.value-list')?.textContent).toBe('cow · dogs · pigs');
  });

  it('shows a word group card by card instead of a histogram', () => {
    create();

    const grades = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.field'))
      .find((f) => f.textContent?.includes('Grades in …')) as HTMLElement;
    const text = grades.textContent?.replace(/\s+/g, ' ') ?? '';
    expect(text).toContain('Grades in … · 3 cards');
    expect(text).toContain('math100'); // label and number are separate spans
    expect(text).toContain('history76');
    expect(grades.querySelector('ul[aria-label]')?.getAttribute('aria-label')).toBe('Grades in … by card');
  });

  it('shows checklist progress as a native progress bar', () => {
    create();

    const bar = (fixture.nativeElement as HTMLElement).querySelector('progress');
    expect(bar?.value).toBe(2);
    expect(bar?.max).toBe(5);
    expect(bar?.getAttribute('aria-label')).toBe('Games checklist');
  });

  it('says there is too little data under 5 cards but still shows the tiles', () => {
    create(of(overview({ totals: { cards: 2, collections: 1, favorites: 0, archived: 3 } })));

    expect(text()).toContain('Add a few more cards to see insights');
    expect(text()).toContain('Archived');
  });

  it('switches to the selected collection, then to a picked one', () => {
    create();

    button('This collection').click();
    render();
    expect(api.overview).toHaveBeenLastCalledWith('books');
    expect(text()).not.toContain('Top collections');
    expect(text()).not.toContain('Collections2');

    const select = (fixture.nativeElement as HTMLElement).querySelector('select') as HTMLSelectElement;
    // The picker shows the selected collection, not the first option (the inbox, pinned first).
    expect(select.value).toBe('books');
    expect(select.selectedOptions[0]?.textContent).toContain('Books');

    select.value = 'games';
    select.dispatchEvent(new Event('change'));
    render();
    expect(api.overview).toHaveBeenLastCalledWith('games');

    button('All collections').click();
    render();
    expect(api.overview).toHaveBeenLastCalledWith(null);
  });

  it('narrows the scope to a top collection when it is tapped', () => {
    create();

    ((fixture.nativeElement as HTMLElement).querySelector('save-app-bar-list button.row') as HTMLButtonElement).click();
    render();

    expect(api.overview).toHaveBeenLastCalledWith('games');
    expect(button('This collection').getAttribute('aria-pressed')).toBe('true');
  });

  it('asks for a connection while offline, without a request, and loads once back online', () => {
    create();
    api.overview.mockClear();

    active.next(false);
    render();
    expect(text()).toContain('Analytics needs a connection');
    expect(api.overview).not.toHaveBeenCalled();

    active.next(true);
    render();
    expect(api.overview).toHaveBeenCalledTimes(1);
  });

  it('shows a skeleton while loading, an error with a retry on failure, and reloads on refresh', () => {
    const pending = new Subject<AnalyticsOverviewResponse>();
    create(pending);
    expect((fixture.nativeElement as HTMLElement).querySelector('[aria-busy="true"]')).not.toBeNull();

    pending.error(new Error('500'));
    render();
    expect(text()).toContain("Couldn't load analytics");

    api.overview.mockReturnValue(of(overview()));
    button('Retry').click();
    render();
    expect(text()).toContain('Card mix');

    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('button.refresh')?.click();
    render();
    expect(api.overview).toHaveBeenCalledTimes(3);
  });

  it('shows nothing broken for a new user with no cards', () => {
    create(of(overview({
      totals: { cards: 0, collections: 0, favorites: 0, archived: 0 },
      byType: [], topCollections: [], activeCollections: [], checklists: [], fields: [],
      weekly: Array.from({ length: 12 }, (_, i) => ({ weekStart: `2026-10-${String(i + 1).padStart(2, '0')}`, count: 0 })),
    })));

    expect(text()).toContain('Add a few more cards to see insights');
    expect(text()).not.toContain('Card mix');
    expect(text()).not.toContain('Checklists');
  });
});
