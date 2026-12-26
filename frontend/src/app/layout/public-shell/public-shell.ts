import { DOCUMENT, NgTemplateOutlet, ViewportScroller } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, ElementRef, inject, Injector, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { AuthService, destination } from '../../core/auth';
import { defaultLanding, formatCompactWeeklyHours, PublicLanding } from '../../core/landing';
import { BrandName } from '../../shared/brand-name/brand-name';
import { LandingPhoto } from '../../shared/landing-photo/landing-photo';
import { MobileNavigation } from '../../shared/mobile-navigation/mobile-navigation';
import { NotificationBell } from '../../shared/notification-bell/notification-bell';
import { formatPublicPhone, PublicContactInfo, unconfiguredPhone } from '../../shared/public-contacts/public-contacts';
import { PublicPrices } from '../../shared/public-prices/public-prices';
import { SkipLink } from '../../shared/skip-link/skip-link';

@Component({
  selector: 'app-public-shell',
  imports: [BrandName, LandingPhoto, MobileNavigation, NgTemplateOutlet, NotificationBell, PublicPrices, RouterLink, SkipLink],
  providers: [PublicContactInfo],
  templateUrl: './public-shell.html',
  styleUrls: ['./public-shell.scss', './public-end-sections.scss'],
})
export class PublicShell {
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly viewportScroller = inject(ViewportScroller);
  private readonly landing = inject(PublicLanding);
  private readonly header = viewChild<ElementRef<HTMLElement>>('header');
  private pendingFragment = inject(ActivatedRoute).snapshot.fragment;
  private pricingReady = false;

  protected readonly auth = inject(AuthService);
  protected readonly publicContacts = inject(PublicContactInfo);
  protected readonly siteName = this.landing.name;
  protected readonly unconfiguredPhone = unconfiguredPhone;
  protected readonly formatPhone = formatPublicPhone;
  protected readonly content = signal(defaultLanding);
  protected readonly contentStatus = signal<'loading' | 'ready' | 'failed'>('loading');
  protected readonly weeklyHours = computed(() => formatCompactWeeklyHours(this.content().weeklyHours));
  protected readonly isStaff = () => this.auth.session()?.roles.some(role => role === 'Admin' || role === 'SuperAdmin') ?? false;
  protected readonly sections = [
    { id: 'services', label: 'Про нас' },
    { id: 'process', label: 'Як це працює' },
    { id: 'prices', label: 'Ціни' },
    { id: 'contacts', label: 'Контакти' },
  ];
  protected readonly stages = [
    { title: 'Запис на огляд', description: 'Оберіть зручний час і опишіть проблему.' },
    { title: 'Огляд автомобіля', description: 'Оглядаємо автомобіль і визначаємо необхідні роботи.' },
    { title: 'Погодження', description: 'Вартість і терміни обговорюємо особисто після огляду.' },
    { title: 'Виконання робіт', description: 'Стежте за перебігом робіт в особистому кабінеті.' },
    { title: 'Оплата та видача', description: 'Оплата відбувається особисто під час отримання автомобіля.' },
  ];
  protected readonly year = new Date().getFullYear();
  protected readonly activeSection = signal<string | null>(null);
  protected readonly sessionLoading = signal(true);
  protected readonly sessionTarget = signal('/login');
  protected readonly sessionLabel = signal('Увійти');

  constructor() {
    this.viewportScroller.setOffset(() => [0, this.header()?.nativeElement.getBoundingClientRect().height ?? 0]);
    this.destroyRef.onDestroy(() => this.viewportScroller.setOffset([0, 0]));
    afterNextRender(() => this.trackSection());
    this.landing.loadContent().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: content => {
        this.content.set(content);
        this.contentStatus.set('ready');
        this.restoreFragment();
      },
      error: () => {
        this.contentStatus.set('failed');
        this.landing.ensureBrand();
        this.restoreFragment();
      },
    });
    this.auth.getSession().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: session => {
        this.sessionTarget.set(session ? destination(session) : '/login');
        this.sessionLabel.set(session ? (session.mustChangePassword ? 'Змінити пароль' : this.isStaff() ? 'Панель керування' : 'Особистий кабінет') : 'Увійти');
        this.sessionLoading.set(false);
      },
      error: () => {
        this.sessionTarget.set('/login');
        this.sessionLabel.set('Перевірити вхід');
        this.sessionLoading.set(false);
      },
    });
  }

  pricesLoaded(): void {
    this.pricingReady = true;
    this.restoreFragment();
  }

  private restoreFragment(): void {
    const fragment = this.pendingFragment;
    if (!fragment || this.contentStatus() === 'loading') return;
    if (!this.pricingReady && (fragment === 'prices' || fragment === 'contacts')) return;
    afterNextRender(() => {
      if (this.pendingFragment === fragment) {
        this.pendingFragment = null;
        this.viewportScroller.scrollToAnchor(fragment);
      }
    }, { injector: this.injector });
  }

  private trackSection(): void {
    const browser = this.document.defaultView;
    const header = this.header()?.nativeElement;
    if (!browser || !header) return;

    const updateSection = () => {
      const headerBottom = header.getBoundingClientRect().bottom;
      const current = this.sections.filter(section => {
        const element = this.document.getElementById(section.id);
        return element && element.getBoundingClientRect().top <= headerBottom + 2;
      }).at(-1);
      const contacts = this.document.getElementById('contacts');
      const atBottom = browser.scrollY > 0 && browser.scrollY + browser.innerHeight >= this.document.documentElement.scrollHeight - 1;
      this.activeSection.set(atBottom && contacts && contacts.getBoundingClientRect().top < browser.innerHeight ? 'contacts' : current?.id ?? null);
    };
    const updateHeaderHeight = () => {
      this.host.nativeElement.style.setProperty('--public-header-height', `${header.getBoundingClientRect().height}px`);
      updateSection();
    };
    const cancelPendingScroll = () => { this.pendingFragment = null; };
    const interactionEvents = ['wheel', 'touchstart', 'pointerdown', 'keydown'];
    for (const event of interactionEvents) browser.addEventListener(event, cancelPendingScroll, { passive: true });
    browser.addEventListener('scroll', updateSection, { passive: true });
    browser.addEventListener('resize', updateHeaderHeight);
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(updateHeaderHeight);
    observer?.observe(header);
    updateHeaderHeight();
    this.destroyRef.onDestroy(() => {
      observer?.disconnect();
      for (const event of interactionEvents) browser.removeEventListener(event, cancelPendingScroll);
      browser.removeEventListener('scroll', updateSection);
      browser.removeEventListener('resize', updateHeaderHeight);
    });
  }
}
