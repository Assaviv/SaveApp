import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { EMPTY, map, Observable, of, shareReplay, switchMap, take } from 'rxjs';
import { CollectionsFacade, DATA_ACCESS_CONFIG, SYNC_ACTIVE } from '@save-app/data-access';
import { CollectionSelection } from '@save-app/feature-collections';
import { CardType } from '@save-app/models';

/** Card types with two free-text fields: the only ones the server completes. */
export const SUGGEST_CARD_TYPES: readonly CardType[] = [CardType.KEY_VALUE, CardType.STORY];

/** Autocomplete is for one paragraph. Keep at or below the server's `Suggest:MaxValueChars` (default 1000), which rejects longer values. */
export const MAX_SUGGEST_INPUT = 1000;

interface SuggestContext {
  title: string;
  description: string;
  examples: { key: string; value: string }[];
}

// The server cuts each example to its Suggest:MaxExampleChars, so they are sent whole.
const EXAMPLE_COUNT = 3;

/** Asks the server's LLM for the rest of a card field, with the selected collection as context. */
@Injectable({ providedIn: 'root' })
export class CardSuggestService {
  private readonly http = inject(HttpClient);
  private readonly url = inject(DATA_ACCESS_CONFIG).apiBaseUrl.replace(/\/$/, '') + '/Suggest';
  private readonly facade = inject(CollectionsFacade);
  // Signed in (or auth off) and online: the same gate sync uses.
  private readonly active$ = inject(SYNC_ACTIVE);

  // Built from the local Dexie store, so the context costs no server request.
  private readonly context$: Observable<SuggestContext | null> = inject(CollectionSelection).selectedCollection$.pipe(
    switchMap((c) =>
      c
        ? this.facade.cards$(c.id).pipe(
            map((cards) => ({
              title: c.title,
              description: c.description,
              examples: cards
                .filter((card) => typeof card.value === 'string')
                .slice(-EXAMPLE_COUNT)
                .map((card) => ({ key: card.key, value: card.value as string })),
            })),
          )
        : of(null),
    ),
    shareReplay({ bufferSize: 1, refCount: false }),
  );

  /** The text to append to the value: its continuation, or the whole value when it's empty. Completes empty, with no request, while signed out or offline. */
  suggest(cardType: CardType, key: string, value: string): Observable<string> {
    return this.active$.pipe(
      take(1),
      switchMap((active) => (active ? this.context$.pipe(take(1)) : EMPTY)),
      switchMap((collection) =>
        this.http.post<{ text: string }>(this.url, {
          cardType,
          key,
          value,
          collection,
        }),
      ),
      map((r) => r.text),
    );
  }
}
