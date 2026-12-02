import { DOCUMENT } from '@angular/common';
import { inject, InjectionToken } from '@angular/core';
import { combineLatest, distinctUntilChanged, fromEvent, map, merge, Observable, of, shareReplay, startWith } from 'rxjs';
import { DATA_ACCESS_CONFIG } from './config';

/**
 * True while sync may talk to the server: `syncEnabled$` (signed in or auth off) and the device is online.
 * Sync sends no request while it is false. Swap it in tests.
 */
export const SYNC_ACTIVE = new InjectionToken<Observable<boolean>>('SYNC_ACTIVE', {
  providedIn: 'root',
  factory: () => {
    const window = inject(DOCUMENT).defaultView;
    const online$ = window
      ? merge(fromEvent(window, 'online').pipe(map(() => true)), fromEvent(window, 'offline').pipe(map(() => false)))
          .pipe(startWith(window.navigator.onLine))
      : of(true);
    return combineLatest([inject(DATA_ACCESS_CONFIG).syncEnabled$ ?? of(true), online$]).pipe(
      map((values) => values.every(Boolean)),
      distinctUntilChanged(),
      shareReplay({ bufferSize: 1, refCount: false }),
    );
  },
});
