import { APP_INITIALIZER, ApplicationConfig, computed, provideZoneChangeDetection } from '@angular/core';
import { toObservable } from '@angular/core/rxjs-interop';
import { provideRouter, withEnabledBlockingInitialNavigation } from '@angular/router';
import { appRoutes } from './app.routes';
import { CardCreator, SelectedCollectionCardCreator } from '@save-app/feature-inputs';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { DATA_ACCESS_CONFIG, provideDataAccess } from '@save-app/data-access';
import { environment } from '../environments/environments';
import { provideAnimationsAsync } from '@angular/platform-browser/animations/async';
import { authInterceptor, AuthService, KEYCLOAK_CONFIG } from '@save-app/feature-security';
import { provideSettings } from '@save-app/feature-settings';
import { ShareInboxService } from './share/share-inbox.service';

export const appConfig: ApplicationConfig = {
  providers: [
    provideZoneChangeDetection({ eventCoalescing: true }),
    provideRouter(appRoutes, withEnabledBlockingInitialNavigation()),
    {
      provide: KEYCLOAK_CONFIG,
      useValue: environment.auth,
    },
    provideAnimationsAsync(),
    {
      provide: APP_INITIALIZER,
      // Shared items are stored locally either way; they upload once sync is active (signed in + online).
      useFactory: (authService: AuthService, shareInbox: ShareInboxService) => async () => {
        await authService.init();
        shareInbox.start();
      },
      deps: [AuthService, ShareInboxService],
      multi: true,
    },
    provideHttpClient(withInterceptors([authInterceptor])),
    provideDataAccess({ apiBaseUrl: environment.apiBaseUrl }, environment.dataAccess),
    {
      provide: DATA_ACCESS_CONFIG,
      useFactory: (authService: AuthService) => ({
        apiBaseUrl: environment.apiBaseUrl,
        syncEnabled$: toObservable(computed(() => authService.hasAccess)),
      }),
      deps: [AuthService],
    },
    { provide: CardCreator, useExisting: SelectedCollectionCardCreator },
    provideSettings({ sections: ['account', 'waves', 'ai', 'appearance'] }),
  ],
};
