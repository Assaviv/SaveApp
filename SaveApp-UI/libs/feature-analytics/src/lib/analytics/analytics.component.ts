import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { catchError, combineLatest, map, Observable, of, startWith, switchMap } from 'rxjs';
import { AnalyticsOverviewResponse, FieldKind } from '@save-app/contracts';
import { CollectionsFacade, SYNC_ACTIVE } from '@save-app/data-access';
import { CollectionSelection } from '@save-app/feature-collections';
import { BarItem, BarListComponent, ColumnChartComponent } from '@save-app/ui';
import { AnalyticsService } from '../analytics.service';
import {
  allDistinct, cardMixBars, collectionBars, daysAgo, fieldSummary, formatNumber, histogramBars, itemBars, MIN_INSIGHT_CARDS, valueBars, valueList,
  weeklyColumns,
} from '../analytics-view';

export type AnalyticsScope = 'all' | 'one';

export type AnalyticsState =
  | { status: 'loading' }
  | { status: 'offline' }
  | { status: 'no-collection' }
  | { status: 'error' }
  | { status: 'ready'; data: AnalyticsOverviewResponse };

/**
 * The Analytics panel of both apps: automatic insights for all collections or one (FR-1 to FR-7 of
 * 05-analytics/02). The hosts keep the sign-in gate; this panel needs a connection (`SYNC_ACTIVE`).
 */
@Component({
  selector: 'save-app-analytics',
  standalone: true,
  imports: [BarListComponent, ColumnChartComponent],
  templateUrl: './analytics.component.html',
  styleUrl: './analytics.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AnalyticsComponent {
  private readonly api = inject(AnalyticsService);
  private readonly selection = inject(CollectionSelection);

  readonly scope = signal<AnalyticsScope>('all');
  /** A collection picked in the panel; null = the app's selected collection. */
  private readonly pickedId = signal<string | null>(null);
  private readonly reloads = signal(0);

  readonly collections = toSignal(inject(CollectionsFacade).collectionList$, { initialValue: [] });

  /** The collection in scope; null for all collections. */
  readonly collectionId = computed(() => (this.scope() === 'one' ? (this.pickedId() ?? this.selection.selectedId()) : null));

  readonly state = toSignal(this.load(), { initialValue: { status: 'loading' } as AnalyticsState });
  readonly data = computed(() => {
    const s = this.state();
    return s.status === 'ready' ? s.data : null;
  });

  readonly tooLittle = computed(() => (this.data()?.totals.cards ?? 0) < MIN_INSIGHT_CARDS);
  readonly mix = computed(() => cardMixBars(this.data()?.byType ?? []));
  readonly top = computed(() => collectionBars(this.data()?.topCollections ?? []));
  readonly weekly = computed(() => weeklyColumns(this.data()?.weekly ?? []));

  protected readonly FieldKind = FieldKind;
  protected readonly fieldSummary = fieldSummary;
  protected readonly formatNumber = formatNumber;
  protected readonly histogramBars = histogramBars;
  protected readonly itemBars = itemBars;
  protected readonly valueBars = valueBars;
  protected readonly allDistinct = allDistinct;
  protected readonly valueList = valueList;
  protected readonly daysAgo = daysAgo;

  setScope(scope: AnalyticsScope): void {
    if (scope === 'all') this.pickedId.set(null);
    this.scope.set(scope);
  }

  pick(collectionId: string): void {
    this.pickedId.set(collectionId || null);
  }

  /** Tapping a top collection narrows the panel to it. */
  openCollection(item: BarItem): void {
    if (!item.id) return;
    this.pickedId.set(item.id);
    this.scope.set('one');
  }

  refresh(): void {
    this.reloads.update((n) => n + 1);
  }

  private load(): Observable<AnalyticsState> {
    const request$ = combineLatest([toObservable(this.scope), toObservable(this.collectionId), toObservable(this.reloads)]);
    return combineLatest([inject(SYNC_ACTIVE), request$]).pipe(
      switchMap(([active, [scope, collectionId]]) => {
        if (!active) return of<AnalyticsState>({ status: 'offline' });
        if (scope === 'one' && !collectionId) return of<AnalyticsState>({ status: 'no-collection' });
        return this.api.overview(collectionId).pipe(
          map((data): AnalyticsState => ({ status: 'ready', data })),
          catchError(() => of<AnalyticsState>({ status: 'error' })),
          startWith<AnalyticsState>({ status: 'loading' }),
        );
      }),
    );
  }
}
