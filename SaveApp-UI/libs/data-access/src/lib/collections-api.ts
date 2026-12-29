import { InjectionToken } from "@angular/core";
import { CardRequest, CardResponse, CollectionMetadataResponse, CreateCollectionRequest } from "@save-app/contracts";
import { Observable } from "rxjs";
import type { CollectionsDB } from "./collections-db";

/** Reads return the server's shapes, local rows included (fields the server sets get "not synced yet" values). Writes take the request shapes. */
export abstract class CollectionsApi {
  abstract readonly hasUnsyncedChanges$: Observable<boolean>;
  /** Collection metadata only; changes to cards don't emit here. */
  abstract collections$(): Observable<CollectionMetadataResponse[]>;
  /** One collection's cards in `(rank, id)` order; emits only when that collection's cards change. */
  abstract cards$(collectionId: string): Observable<CardResponse[]>;
  /** The card stored on this device, if any. Never sends a request and never loads its collection. */
  abstract getLocalCard(id: string): Promise<CardResponse | undefined>;
  /** New collections are always created empty. */
  abstract insert(collection: CreateCollectionRequest): Promise<void>;
  abstract deleteCollectionById(id: string): Promise<void>;
  /** A card without an `id` gets a new one: the client chooses ids. */
  abstract createCardByCollectionId(collectionId: string, card: CardRequest): Promise<void>;
  abstract deleteCardFromCollection(collectionId: string, cardId: string): Promise<void>;
  /** Content only: the stored rank and collection stay. */
  abstract updateCardFromCollection(collectionId: string, card: CardResponse): Promise<void>;
  /** Moves a card to `rank` in the target (same collection = reorder). Without a rank the local store picks one at the end; the server always receives one. */
  abstract moveCard(fromCollectionId: string, toCollectionId: string, cardId: string, rank?: string): Promise<void>;
  abstract syncNow(): Promise<void>;
  /** Downloads a collection's cards the first time it is opened; a no-op once loaded or while loading. */
  abstract loadCards(collectionId: string): Promise<void>;
  abstract cardSynced$(cardId: string): Observable<boolean>;
}

export const REMOTE_COLLECTIONS_API = new InjectionToken<CollectionsDB>('REMOTE_COLLECTIONS_API');
