import { inject, Injectable } from '@angular/core';
import { distinctUntilChanged, firstValueFrom, map, Observable, shareReplay, switchMap } from 'rxjs';
import { CardRequest, CardResponse, CollectionKind, CollectionMetadataResponse, UpdateCollectionRequest } from '@save-app/contracts';
import { CollectionsApi } from './collections-api';
import { trimCardText } from './card-text';
import { isValidRank, rankBetween, ranksBetween } from './rank';

@Injectable({ providedIn: 'root' })
export class CollectionsFacade {
  private readonly api = inject(CollectionsApi);

  readonly collections$: Observable<CollectionMetadataResponse[]> = this.api
    .collections$()
    .pipe(
      map(pinInboxFirst),
      shareReplay({ bufferSize: 1, refCount: false }),
    );

  readonly inbox$: Observable<CollectionMetadataResponse | null> = this.collections$.pipe(
    map((all) => all.find(isInbox) ?? null),
  );

  /** `collections$` without the emissions where only versions changed, for views that show the details. */
  readonly collectionList$: Observable<CollectionMetadataResponse[]> = this.collections$.pipe(
    distinctUntilChanged(sameCollectionDetails),
  );

  cards$(collectionId: string): Observable<CardResponse[]> {
    return this.api.cards$(collectionId);
  }

  /** The card stored on this device, if any. Never sends a request and never loads its collection. */
  getLocalCard(id: string): Promise<CardResponse | undefined> {
    return this.api.getLocalCard(id);
  }

  cardSynced$(cardId: string): Observable<boolean> {
    return this.api.cardSynced$(cardId);
  }

  readonly hasUnsyncedChanges$ = this.collections$.pipe(
    switchMap(() => this.api.hasUnsyncedChanges$),
    shareReplay({ bufferSize: 1, refCount: true }),
  );

  /**
   * A card without an `id` gets a new one. It is stamped with the device's `createdAt`, which the outbox keeps,
   * so a card created offline keeps the time it was made, not the upload time.
   */
  createCard(collectionId: string, card: CardRequest): Promise<void> {
    return this.api.createCardByCollectionId(collectionId, { createdAt: new Date().toISOString(), ...trimCardText(card) });
  }

  updateCard(collectionId: string, card: CardResponse): Promise<void> {
    return this.api.updateCardFromCollection(collectionId, trimCardText(card));
  }

  deleteCard(collectionId: string, cardId: string): Promise<void> {
    return this.api.deleteCardFromCollection(collectionId, cardId);
  }

  /** Moves a card to the end of another collection. It keeps its id, so the server keeps its embedding. */
  moveCard(fromCollectionId: string, toCollectionId: string, cardId: string): Promise<void> {
    if (fromCollectionId === toCollectionId) return Promise.resolve();
    return this.api.moveCard(fromCollectionId, toCollectionId, cardId);
  }

  /**
   * Moves `cards[from]` to index `to`. Only that card changes: it gets a rank between its new neighbours
   * and is sent as a move within the same collection.
   */
  async reorderCards(collectionId: string, cards: CardResponse[], from: number, to: number): Promise<void> {
    if (from === to) return;
    const ordered = [...cards];
    const [moved] = ordered.splice(from, 1);
    ordered.splice(to, 0, moved);

    const before = ordered[to - 1];
    const after = ordered[to + 1];
    if (canRankBetween(before, after)) {
      return this.api.moveCard(collectionId, collectionId, moved.id, rankBetween(before?.rank ?? null, after?.rank ?? null));
    }

    // Neighbours tie (two devices appended at once) or have no valid rank: re-rank the whole list,
    // sending a move only for the cards whose rank actually changes.
    const ranks = ranksBetween(null, null, ordered.length);
    for (const [i, card] of ordered.entries()) {
      if (card.rank !== ranks[i]) await this.api.moveCard(collectionId, collectionId, card.id, ranks[i]);
    }
  }

  /** Creates an empty collection with these details (title, description, emoji) and a new id, which is returned. */
  async insertCollection(collection: UpdateCollectionRequest): Promise<string> {
    const id = crypto.randomUUID();
    await this.api.insert({ ...collection, id, createdAt: new Date().toISOString() }); // device time, see createCard
    return id;
  }

  /** The inbox can't be deleted; asking to is a no-op. */
  async deleteCollection(id: string): Promise<void> {
    const all = await firstValueFrom(this.collections$);
    if (all.some((c) => c.id === id && isInbox(c))) return;
    return this.api.deleteCollectionById(id);
  }

  syncNow(): Promise<void> {
    return this.api.syncNow();
  }

  /** Call when a collection is opened: its cards download the first time, later calls do nothing. */
  loadCards(collectionId: string): Promise<void> {
    return this.api.loadCards(collectionId);
  }

}

function sameCollectionDetails(a: CollectionMetadataResponse[], b: CollectionMetadataResponse[]): boolean {
  return (
    a.length === b.length &&
    a.every((x, i) =>
      x.id === b[i].id && x.title === b[i].title && x.description === b[i].description &&
      x.emoji === b[i].emoji && x.kind === b[i].kind)
  );
}

function isInbox(c: CollectionMetadataResponse): boolean {
  return c.kind === CollectionKind.INBOX;
}

/** Keeps the inbox pinned at the top; the rest stay in their original order. */
function pinInboxFirst(all: CollectionMetadataResponse[]): CollectionMetadataResponse[] {
  const inbox = all.find(isInbox);
  return inbox ? [inbox, ...all.filter((c) => c !== inbox)] : all;
}

/** True when a rank strictly between the two neighbours exists (a missing neighbour = open end). */
function canRankBetween(before: CardResponse | undefined, after: CardResponse | undefined): boolean {
  if (before && !isValidRank(before.rank)) return false;
  if (after && !isValidRank(after.rank)) return false;
  return !before || !after || before.rank! < after.rank!;
}
