import { InjectionToken } from "@angular/core";
import { Card, CollectionMetadata } from "@save-app/models";
import { Observable } from "rxjs";
import type { CollectionsDB } from "./collections-db";

export abstract class CollectionsApi {
  abstract readonly hasUnsyncedChanges$: Observable<boolean>;
  /** Collection metadata only; changes to cards don't emit here. */
  abstract collections$(): Observable<CollectionMetadata[]>;
  /** One collection's cards in `(rank, id)` order; emits only when that collection's cards change. */
  abstract cards$(collectionId: string): Observable<Card[]>;
  /** New collections are always created empty. */
  abstract insert(collection: CollectionMetadata): Promise<void>;
  abstract deleteCollectionById(id: string): Promise<void>;
  abstract createCardByCollectionId(collectionId: string, card: Card): Promise<void>;
  abstract deleteCardFromCollection(collectionId: string, cardId: string): Promise<void>;
  abstract updateCardFromCollection(collectionId: string, card: Card): Promise<void>;
  /** Moves a card to `rank` in the target (same collection = reorder). Without a rank the local store picks one at the end; the server always receives one. */
  abstract moveCard(fromCollectionId: string, toCollectionId: string, cardId: string, rank?: string): Promise<void>;
  abstract syncNow(): Promise<void>;
  /** Downloads a collection's cards the first time it is opened; a no-op once loaded or while loading. */
  abstract loadCards(collectionId: string): Promise<void>;
  abstract cardSynced$(cardId: string): Observable<boolean>;
}

export const REMOTE_COLLECTIONS_API = new InjectionToken<CollectionsDB>('REMOTE_COLLECTIONS_API');
