import {
  ApplicationConfig,
  provideBrowserGlobalErrorListeners,
  provideZonelessChangeDetection,
} from '@angular/core';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideClientHydration } from '@angular/platform-browser';
import { provideRouter, withInMemoryScrolling, withViewTransitions } from '@angular/router';
import { routes } from './app.routes';
import { API_INTERCEPTORS } from './http/api-interceptors';
import { onViewTransitionCreated } from './view-transitions';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideZonelessChangeDetection(),
    provideClientHydration(),
    provideHttpClient(withInterceptors([...API_INTERCEPTORS])),
    // No withPreloading(): the default is NoPreloading, so the protected detail chunk is only
    // fetched when someone navigates to it.
    provideRouter(
      routes,
      // withViewTransitions() wraps each navigation in document.startViewTransition(). Browsers
      // without it just navigate normally.
      withViewTransitions({ skipInitialTransition: true, onViewTransitionCreated }),
      // Restores scroll on Back/Forward and resets it to the top on a new navigation.
      withInMemoryScrolling({ scrollPositionRestoration: 'enabled' }),
    ),
  ],
};
