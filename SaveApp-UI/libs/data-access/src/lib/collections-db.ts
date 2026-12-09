import { inject, Injectable } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { firstValueFrom, Observable } from 'rxjs';
import { CardRequest, ChangesResponse, CollectionResponse, CreateCollectionRequest, DeleteCardRequest, MoveCardRequest } from '@save-app/contracts';
import { DATA_ACCESS_CONFIG } from './config';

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
  collection(id: string): Observable<CollectionResponse> {
    return this.http.get<CollectionResponse>(this.url(id));
  }

  async insert(collection: CreateCollectionRequest): Promise<void> {
    await firstValueFrom(this.http.post<void>(this.url(), collection));
  }

  async deleteCollectionById(id: string): Promise<void> {
    await firstValueFrom(this.http.delete<void>(this.url(id)));
  }

  async createCardByCollectionId(id: string, newCard: CardRequest): Promise<void> {
    await firstValueFrom(
      this.http.post<void>(this.url(id, 'Cards'), newCard),
    );
  }

  async deleteCardFromCollection(collectionId: string, cardId: string): Promise<void> {
    await firstValueFrom(
      this.http.delete<void>(this.url(collectionId, 'Cards'), {
        body: { cardId } satisfies DeleteCardRequest,
      }),
    );
  }

  async updateCardFromCollection(collectionId: string, cardToUpdate: CardRequest): Promise<void> {
    await firstValueFrom(
      this.http.put<void>(this.url(collectionId, 'Cards'), cardToUpdate),
    );
  }

  async moveCard(_fromCollectionId: string, toCollectionId: string, cardId: string, rank: string): Promise<void> {
    await firstValueFrom(
      this.http.post<void>(this.url(toCollectionId, 'Cards', cardId, 'move'), { rank } satisfies MoveCardRequest),
    );
  }

  private url(...segments: string[]): string {
    return [this.baseUrl, ...segments.map(encodeURIComponent)].join('/');
  }
}
