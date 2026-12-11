import { Injectable, signal } from '@angular/core';

/** The card to scroll to and flash in the open collection (set by a host, e.g. from a chat source). Cleared once shown. */
@Injectable({ providedIn: 'root' })
export class CardHighlight {
  readonly id = signal<string | null>(null);
}
