import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable } from 'rxjs';
import { DATA_ACCESS_CONFIG } from '@save-app/data-access';
import { AnalyticsOverviewResponse } from '@save-app/contracts';

/** Reads the server's automatic insights (`GET api/Analytics/overview`) through the gateway; `authInterceptor` adds the token. */
@Injectable({ providedIn: 'root' })
export class AnalyticsService {
  private readonly http = inject(HttpClient);
  private readonly url = inject(DATA_ACCESS_CONFIG).apiBaseUrl.replace(/\/$/, '') + '/Analytics/overview';

  /** All collections when `collectionId` is null, else that one collection. */
  overview(collectionId: string | null): Observable<AnalyticsOverviewResponse> {
    return this.http.get<AnalyticsOverviewResponse>(this.url, collectionId ? { params: { collectionId } } : {});
  }
}
