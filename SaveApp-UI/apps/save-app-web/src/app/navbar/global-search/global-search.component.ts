import {
  Component,
  computed,
  ElementRef,
  HostListener,
  inject,
  signal,
  ViewChild,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import {
  BehaviorSubject,
  combineLatest,
  debounceTime,
  distinctUntilChanged,
  map,
  of,
  ReplaySubject,
  share,
  switchMap,
  timer,
} from 'rxjs';
import { CardResponse, CollectionMetadataResponse } from '@save-app/contracts';
import { CollectionsFacade } from '@save-app/data-access';
import { CollectionSelection } from '@save-app/feature-collections';
import { CardHighlight } from '@save-app/feature-cards';
import { CARD_GLYPHS, preview } from '@save-app/feature-chat';
import { matchAll, SearchResults } from './search-match';

type Option =
  | { kind: 'collection'; item: CollectionMetadataResponse }
  | { kind: 'card'; item: CardResponse };

/**
 * Navbar search over the local store (no server call): matching collections and cards in a dropdown.
 * Only cards already on this device are found (opened collections plus synced deltas).
 */
@Component({
  selector: 'save-app-global-search',
  standalone: true,
  templateUrl: './global-search.component.html',
  styleUrl: './global-search.component.scss',
})
export class GlobalSearchComponent {
  private readonly facade = inject(CollectionsFacade);
  private readonly selection = inject(CollectionSelection);
  private readonly cardHighlight = inject(CardHighlight);
  private readonly host = inject(ElementRef<HTMLElement>);
  @ViewChild('input') private readonly input?: ElementRef<HTMLInputElement>;

  readonly glyphs = CARD_GLYPHS;
  readonly query = signal('');
  readonly open = signal(false);
  readonly active = signal(0);

  private readonly query$ = new BehaviorSubject('');

  // Every local card, one live query per collection. Kept for a second after the last subscriber,
  // so typing doesn't re-open them on every keystroke.
  private readonly data$ = this.facade.collectionList$.pipe(
    switchMap((collections) =>
      (collections.length
        ? combineLatest(collections.map((c) => this.facade.cards$(c.id)))
        : of([])
      ).pipe(map((cards) => ({ collections, cards: cards.flat() }))),
    ),
    share({
      connector: () => new ReplaySubject(1),
      resetOnRefCountZero: () => timer(1000),
    }),
  );

  readonly results = toSignal(
    this.query$.pipe(
      debounceTime(120),
      map((q) => q.trim()),
      distinctUntilChanged(),
      switchMap((q) =>
        q
          ? this.data$.pipe(
              map(({ collections, cards }) =>
                matchAll(q, collections, cards, (card) => preview(card).line),
              ),
            )
          : of(null),
      ),
    ),
    { initialValue: null as SearchResults | null },
  );

  /** Card rows with their preview and their index in the whole option list (after the collections). */
  readonly cardRows = computed(() => {
    const r = this.results();
    if (!r) return [];
    return r.cards.map((card, j) => ({
      card,
      preview: preview(card),
      index: r.collections.length + j,
    }));
  });

  private readonly titles = toSignal(
    this.facade.collections$.pipe(
      map((all) => new Map(all.map((c) => [c.id, c.title]))),
    ),
    { initialValue: new Map<string, string>() },
  );

  collectionTitle(id: string): string {
    return this.titles().get(id) ?? '';
  }

  /** Collections first, then cards: the order of the dropdown and of arrow-key navigation. */
  options(): Option[] {
    const r = this.results();
    if (!r) return [];
    return [
      ...r.collections.map((item) => ({ kind: 'collection' as const, item })),
      ...r.cards.map((item) => ({ kind: 'card' as const, item })),
    ];
  }

  onInput(value: string): void {
    this.query.set(value);
    this.query$.next(value);
    this.active.set(0);
    this.open.set(true);
  }

  onKeydown(event: KeyboardEvent): void {
    const count = this.options().length;
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        if (count) this.active.set((this.active() + 1) % count);
        this.open.set(true);
        break;
      case 'ArrowUp':
        event.preventDefault();
        if (count) this.active.set((this.active() - 1 + count) % count);
        break;
      case 'Enter': {
        const option = this.options()[this.active()];
        if (option) this.choose(option);
        break;
      }
      case 'Escape':
        if (this.open()) this.open.set(false);
        else this.clear();
        break;
    }
  }

  choose(option: Option): void {
    if (option.kind === 'collection') {
      this.selection.select(option.item.id);
    } else {
      this.selection.select(option.item.collectionId);
      this.cardHighlight.id.set(option.item.id);
    }
    this.clear();
    this.input?.nativeElement.blur();
  }

  clear(): void {
    this.onInput('');
    this.open.set(false);
  }

  // Ctrl/Cmd+F focuses the search from anywhere (instead of the browser's find in page).
  @HostListener('document:keydown', ['$event'])
  onShortcut(event: KeyboardEvent): void {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'f') {
      event.preventDefault();
      this.input?.nativeElement.focus();
      this.input?.nativeElement.select();
    }
  }

  @HostListener('document:pointerdown', ['$event'])
  onOutsidePointer(event: PointerEvent): void {
    if (!this.host.nativeElement.contains(event.target as Node))
      this.open.set(false);
  }
}
