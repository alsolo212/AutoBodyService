import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, TitleStrategy } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';
import { defaultLanding, LandingBrand, PublicLanding } from './core/landing';
import { SiteTitle } from './core/site-title';

describe('App', () => {
  it('renders the public shell through the router', async () => {
    await TestBed.configureTestingModule({ imports: [App], providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()] }).compileComponents();
    const fixture = TestBed.createComponent(App);
    await TestBed.inject(Router).navigateByUrl('/');
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).querySelector('h1')?.textContent).toContain('Турбота про авто');
  });

  it('uses the published brand in the document title and replaces the favicon after changes', async () => {
    TestBed.configureTestingModule({ imports: [App], providers: [
      provideRouter(routes), provideHttpClient(), provideHttpClientTesting(),
      { provide: TitleStrategy, useClass: SiteTitle },
    ] });
    const link = document.createElement('link');
    link.id = 'site-favicon';
    link.rel = 'icon';
    document.head.append(link);
    try {
      const fixture = TestBed.createComponent(App);
      const router = TestBed.inject(Router);
      const http = TestBed.inject(HttpTestingController);
      const brand: LandingBrand = { ...defaultLanding.brand, nameWords: ['міЙсервІс'], style: 'darkGreen', favicon: 'wheel' };
      await router.navigateByUrl('/forgot-password');
      http.expectOne('/api/public/landing/brand').flush(brand);
      http.expectOne('/api/public/contacts').flush({ phone: null, address: null, workingHours: null });
      await fixture.whenStable();
      expect(document.title).toBe('Відновлення доступу — міЙсервІс');
      expect(link.getAttribute('href')).toBe('/brand/wheel.svg');
      expect(fixture.nativeElement.querySelector('.auth-header .brand-name').textContent).toBe('міЙсервІс');
      expect(fixture.nativeElement.querySelector('.auth-header .brand-name__green')).toBeNull();

      const faviconUrl = '/api/public/landing/media/7c98a9c3-0952-4544-8830-8cbd70b6914b';
      const changed: LandingBrand = { ...brand, nameWords: ['Нова', 'Назва'], favicon: 'custom', faviconUrl };
      TestBed.inject(PublicLanding).updatePublishedBrand(changed);
      await fixture.whenStable();
      expect(document.title).toBe('Відновлення доступу — НоваНазва');
      expect(link.getAttribute('href')).toBe(faviconUrl);
      expect(fixture.nativeElement.querySelector('.auth-header .brand-name').textContent).toBe('НоваНазва');

      await router.navigateByUrl('/');
      http.expectOne('/api/public/landing').flush({ ...defaultLanding, brand: changed });
      http.expectOne('/api/public/contacts').flush({ phone: null, address: null, workingHours: null });
      http.expectOne('/api/prices').flush([]);
      http.expectOne('/api/auth/session').flush(null, { status: 401, statusText: 'Unauthorized' });
      await fixture.whenStable();
      expect(document.title).toBe('НоваНазва');
      expect(link.getAttribute('href')).toBe(faviconUrl);
      http.verify();
    } finally {
      link.remove();
    }
  });
});
