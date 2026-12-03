import { inject, Injectable } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { firstValueFrom, Observable } from 'rxjs';
import { Card, CollectionMetadata } from '@save-app/models';
import { DATA_ACCESS_CONFIG } from './config';

/** A card in a changes page: flat, with the collection it is in now. */
export type ChangedCard = Card & { collectionId: string };

/** A deleted row. `collectionId` is set for cards only. */
export interface DeletedRow {
  kind: 'card' | 'collection';
  id: string;
  collectionId?: string | null;
  version: number;
}

/** One page of `GET api/Sync/changes`. Send `version` as the next `since` and repeat while `hasMore`. */
export interface ChangesResponse {
  version: number;
  hasMore: boolean;
  /** Answer to `since=0`: every collection (metadata), no cards or deletions. */
  reset: boolean;
  collections: CollectionMetadata[];
  cards: ChangedCard[];
  deleted: DeletedRow[];
}

/** The HTTP client for the collections API. `DexieCollectionsDB` syncs through it; components use `CollectionsFacade`. */
@Injectable({
  providedIn: 'root',
})
export class CollectionsDB {
  private readonly http = inject(HttpClient);
  private readonly apiUrl = inject(DATA_ACCESS_CONFIG).apiBaseUrl.replace(/\/$/, '');
  private readonly baseUrl = this.apiUrl + '/Collections';

  /** What changed after version `since`; `since=0` is a reset. The server clamps `limit` (default 500). */
  changes(since: number, limit?: number): Observable<ChangesResponse> {
    let params = new HttpParams().set('since', since);
    if (limit !== undefined) params = params.set('limit', limit);
    return this.http.get<ChangesResponse>(this.apiUrl + '/Sync/changes', { params });
  }

  /** One collection with all its cards, in display order. */
  collection(id: string): Observable<CollectionMetadata & { cards: Card[] }> {
    return this.http.get<CollectionMetadata & { cards: Card[] }>(this.url(id));
  }

  async insert(collection: CollectionMetadata): Promise<void> {
    // The server's CreateCollectionRequest requires `cards`; a new collection is always empty.
    await firstValueFrom(this.http.post<void>(this.url(), { ...collection, cards: [] }));
  }

  async deleteCollectionById(id: string): Promise<void> {
    await firstValueFrom(this.http.delete<void>(this.url(id)));
  }

  async createCardByCollectionId(id: string, newCard: Card): Promise<void> {
    await firstValueFrom(
      this.http.post<void>(this.url(id, 'Cards'), newCard),
    );
  }

  async deleteCardFromCollection(collectionId: string, cardId: string): Promise<void> {
    await firstValueFrom(
      this.http.delete<void>(this.url(collectionId, 'Cards'), {
        body: { cardId: cardId },
      }),
    );
  }

  async updateCardFromCollection(collectionId: string, cardToUpdate: Card): Promise<void> {
    await firstValueFrom(
      this.http.put<void>(this.url(collectionId, 'Cards'), cardToUpdate),
    );
  }

  async moveCard(_fromCollectionId: string, toCollectionId: string, cardId: string, rank?: string): Promise<void> {
    await firstValueFrom(
      this.http.post<void>(this.url(toCollectionId, 'Cards', cardId, 'move'), { rank }),
    );
  }

  private url(...segments: string[]): string {
    return [this.baseUrl, ...segments.map(encodeURIComponent)].join('/');
  }
}
