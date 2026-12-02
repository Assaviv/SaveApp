import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom, Observable } from 'rxjs';
import { Card, DBCollection } from '@save-app/models';
import { DATA_ACCESS_CONFIG } from './config';

/** The HTTP client for the collections API. `DexieCollectionsDB` syncs through it; components use `CollectionsFacade`. */
@Injectable({
  providedIn: 'root',
})
export class CollectionsDB {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = inject(DATA_ACCESS_CONFIG).apiBaseUrl.replace(/\/$/, '') + '/Collections';

  retrieveCollections(): Observable<DBCollection[]> {
    return this.http.get<DBCollection[]>(this.url());
  }

  async insert(collection: DBCollection): Promise<void> {
    await firstValueFrom(this.http.post<void>(this.url(), collection));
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
