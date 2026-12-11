import { Injectable, signal } from '@angular/core';

/** The card to scroll to and flash in the open collection (set by a host, e.g. from a chat source). Cleared once shown. */
@Injectable({ providedIn: 'root' })
export class CardHighlight {
  // equal: never, so a second click on the same card shows it again.
  readonly id = signal<string | null>(null, { equal: () => false });
}
