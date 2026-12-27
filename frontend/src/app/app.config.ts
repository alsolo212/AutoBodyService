import { provideHttpClient, withInterceptors, withXsrfConfiguration } from '@angular/common/http';
import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter, TitleStrategy, withInMemoryScrolling } from '@angular/router';
import { routes } from './app.routes';
import { language } from './core/i18n/locale';
import { SiteTitle } from './core/site-title';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideHttpClient(
      withXsrfConfiguration({ cookieName: 'XSRF-TOKEN', headerName: 'RequestVerificationToken' }),
      withInterceptors([(request, next) => next(request.url.startsWith('/api/')
        ? request.clone({ setHeaders: { 'Accept-Language': language() } })
        : request)]),
    ),
    { provide: TitleStrategy, useClass: SiteTitle },
    provideRouter(routes, withInMemoryScrolling({ anchorScrolling: 'enabled' }))
  ]
};
