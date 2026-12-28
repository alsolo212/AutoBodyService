import { HttpResponse, provideHttpClient, withInterceptors, withXsrfConfiguration } from '@angular/common/http';
import { ApplicationConfig, inject, provideBrowserGlobalErrorListeners } from '@angular/core';
import { tap } from 'rxjs';
import { AdminDataChanges } from './core/admin-navigation-counts';
import { provideRouter, TitleStrategy, withInMemoryScrolling } from '@angular/router';
import { routes } from './app.routes';
import { language } from './core/i18n/locale';
import { SiteTitle } from './core/site-title';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideHttpClient(
      withXsrfConfiguration({ cookieName: 'XSRF-TOKEN', headerName: 'RequestVerificationToken' }),
      withInterceptors([(request, next) => {
        const changes = inject(AdminDataChanges);
        return next(request.url.startsWith('/api/')
          ? request.clone({ setHeaders: { 'Accept-Language': language() } })
          : request).pipe(tap(event => {
            if (event instanceof HttpResponse && request.url.startsWith('/api/') &&
                ['POST', 'PUT', 'PATCH', 'DELETE'].includes(request.method)) changes.changed.next();
          }));
      }]),
    ),
    { provide: TitleStrategy, useClass: SiteTitle },
    provideRouter(routes, withInMemoryScrolling({ anchorScrolling: 'enabled' }))
  ]
};
