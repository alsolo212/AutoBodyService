import { ViewportScroller } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { defaultLanding, PublicLandingContent } from '../../core/landing';
import { NotificationRealtime } from '../../core/notification-realtime';
import { PublicShell } from './public-shell';

describe('public shell', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({ imports: [PublicShell], providers: [
      provideRouter([]), provideHttpClient(), provideHttpClientTesting(),
      { provide: NotificationRealtime, useValue: { history: signal([]), unreadCount: signal(0), loading: signal(false), loaded: signal(true), error: signal(''), refresh: () => {} } },
    ] });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  async function start(landing = defaultLanding, contacts = { phone: null, address: null, workingHours: null } as { phone: string | null; address: string | null; workingHours: string | null }) {
    const fixture = TestBed.createComponent(PublicShell);
    await fixture.whenStable();
    http.expectOne('/api/prices').flush([]);
    http.expectOne('/api/public/contacts').flush(contacts);
    http.expectOne('/api/public/landing').flush(landing);
    return fixture;
  }

  it('shows anonymous sign-in, five stages and unconfigured contacts', async () => {
    const fixture = await start();
    http.expectOne('/api/auth/session').flush(null, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('.header-action')?.getAttribute('href')).toBe('/login');
    expect(element.querySelectorAll('#process .process-list li')).toHaveLength(5);
    expect(element.querySelector('#contacts')?.textContent).toContain('ще не налаштовано');
    expect(element.querySelector('#contacts')?.textContent).not.toContain('Години роботи');
    expect(element.querySelectorAll('app-landing-photo')).toHaveLength(3);
    expect(element.querySelector('app-landing-photo img')).toBeNull();
    expect(element.querySelectorAll('a[href="/account/book"]')).toHaveLength(2);
    expect(element.querySelector('.footer-contacts__link')?.getAttribute('href')).toBe('#contacts');
    expect(element.querySelector('.footer-contacts address')).toBeNull();
  });

  it('uses the verified role session destination', async () => {
    const fixture = await start();
    http.expectOne('/api/auth/session').flush({ name: 'Admin', phone: '', roles: ['Admin'], mustChangePassword: false });
    await fixture.whenStable();
    expect(fixture.nativeElement.querySelector('.header-action')?.getAttribute('href')).toBe('/admin');
    expect(fixture.nativeElement.querySelector('.header-action')?.textContent).toContain('Панель керування');
  });

  it('restores the requested contacts anchor after the public content and prices finish loading', async () => {
    Object.defineProperty(TestBed.inject(ActivatedRoute).snapshot, 'fragment', { configurable: true, value: 'contacts' });
    const scroll = vi.spyOn(TestBed.inject(ViewportScroller), 'scrollToAnchor').mockImplementation(() => {});
    try {
      const fixture = await start();
      http.expectOne('/api/auth/session').flush(null, { status: 401, statusText: 'Unauthorized' });
      await fixture.whenStable();
      expect(scroll).toHaveBeenCalledWith('contacts');
    } finally {
      scroll.mockRestore();
    }
  });

  it('renders saved content, ordered split hours and a photo position, retaining the frame on an image error', async () => {
    const landing: PublicLandingContent = {
      ...defaultLanding,
      brand: { ...defaultLanding.brand, nameWords: ['Мій', 'Авто', 'Сервіс'], tagline: '', style: 'greenDark' },
      hero: { ...defaultLanding.hero, highlight: '', title: 'Новий заголовок', photo: { url: '/api/public/landing/media/example', positionX: 25, positionY: 75 } },
      footer: { description: 'Збережена фраза' },
      weeklyHours: [{ dayOfWeek: 1, start: '13:00:00', end: '17:00:00' }, { dayOfWeek: 1, start: '08:00:00', end: '12:00:00' }],
    };
    const fixture = await start(landing, { phone: '+380000000000', address: 'Тестова адреса', workingHours: 'Інший графік' });
    http.expectOne('/api/auth/session').flush(null, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('h1')?.textContent).toBe('Новий заголовок');
    expect(element.querySelector('h1 em')).toBeNull();
    expect(element.querySelector('.site-header .brand-name__green')?.textContent).toBe('МійАвто');
    expect(element.querySelector('.site-header .brand-tagline')).toBeNull();
    expect(element.querySelector('.site-footer')?.textContent).toContain('Збережена фраза');
    expect(element.querySelector('.site-footer a[href="tel:+380000000000"]')).not.toBeNull();
    expect(Array.from(element.querySelectorAll('.site-footer nav a'), link => link.textContent?.trim()))
      .toEqual(['Про нас', 'Як це працює', 'Ціни']);
    expect(element.querySelectorAll('.site-footer a[href="#contacts"]')).toHaveLength(1);
    expect(element.querySelector('.footer-contacts address')?.textContent).toContain('Тестова адреса');
    expect(element.querySelector('.weekly-hours dd')?.textContent).toBe('08:00–12:00, 13:00–17:00');
    expect(element.querySelectorAll('.weekly-hours dd')).toHaveLength(2);
    expect(element.querySelector('.weekly-hours dt')?.getAttribute('aria-label')).toBe('Понеділок');
    expect(element.querySelectorAll('.weekly-hours dt')[1]?.getAttribute('aria-label')).toBe('Вівторок – Неділя');
    expect(element.querySelector('#contacts a[href="tel:+380000000000"]')).not.toBeNull();
    expect(element.querySelector('#contacts a[href="tel:+380000000000"]')?.textContent).toBe('+380 00 000 00 00');
    expect(element.querySelector('#contacts')?.textContent).not.toContain('Інший графік');
    const image = element.querySelector<HTMLImageElement>('app-landing-photo img')!;
    expect(image.style.objectPosition).toBe('25% 75%');
    image.dispatchEvent(new Event('error'));
    await fixture.whenStable();
    expect(element.querySelector('app-landing-photo img')).toBeNull();
    expect(element.querySelector('app-landing-photo .photo__surface')).not.toBeNull();
  });

  it('keeps the default page when published content and brand cannot be loaded', async () => {
    const fixture = TestBed.createComponent(PublicShell);
    await fixture.whenStable();
    http.expectOne('/api/public/landing').flush(null, { status: 503, statusText: 'Unavailable' });
    http.expectOne('/api/public/landing/brand').flush(null, { status: 503, statusText: 'Unavailable' });
    http.expectOne('/api/prices').flush([]);
    http.expectOne('/api/public/contacts').flush({ phone: null, address: null, workingHours: null });
    http.expectOne('/api/auth/session').flush(null, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('.site-header .brand-name')?.textContent).toBe('AutoBodyService');
    expect(element.querySelector('h1')?.textContent).toContain('Увага до деталей');
    expect(element.querySelector('#contacts')?.textContent).toContain('Графік роботи тимчасово недоступний');
  });
});
