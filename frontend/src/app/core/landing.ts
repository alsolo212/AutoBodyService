import { HttpClient } from '@angular/common/http';
import { computed, DestroyRef, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription, tap } from 'rxjs';
import { API_BASE_URL } from './api-config';

export type LandingBrandStyle = 'dark' | 'green' | 'darkGreen' | 'greenDark';
export type LandingFavicon = 'car' | 'wheel' | 'abstract' | 'custom';

export interface LandingBrand {
  nameWords: string[];
  tagline: string;
  style: LandingBrandStyle;
  favicon: LandingFavicon;
  faviconUrl: string | null;
}

export interface LandingPhotoData {
  url: string | null;
  positionX: number;
  positionY: number;
}

export interface LandingHero {
  eyebrow: string;
  title: string;
  highlight: string;
  description: string;
  photo: LandingPhotoData;
}

export interface LandingAbout {
  eyebrow: string;
  title: string;
  description: string;
  advantages: { title: string; description: string }[];
  photo: LandingPhotoData;
}

export interface LandingContacts {
  photo: LandingPhotoData;
}

export interface LandingFooter {
  description: string;
}

export interface LandingContent {
  brand: LandingBrand;
  hero: LandingHero;
  about: LandingAbout;
  contacts: LandingContacts;
  footer: LandingFooter;
}

export interface LandingHours {
  dayOfWeek: number;
  start: string;
  end: string;
}

export interface PublicLandingContent extends LandingContent {
  weeklyHours: LandingHours[];
}

const defaultPhoto: LandingPhotoData = { url: null, positionX: 50, positionY: 50 };

export const defaultLanding: PublicLandingContent = {
  brand: {
    nameWords: ['AutoBody', 'Service'],
    tagline: 'СЕРВІС КУЗОВНОГО РЕМОНТУ',
    style: 'darkGreen',
    favicon: 'car',
    faviconUrl: null,
  },
  hero: {
    eyebrow: 'КУЗОВНИЙ РЕМОНТ',
    title: 'Увага до деталей.',
    highlight: 'Турбота про авто.',
    description: 'Від першого огляду до повернення автомобіля — зрозумілий процес і вся інформація про ремонт в одному місці.',
    photo: defaultPhoto,
  },
  about: {
    eyebrow: 'НАШ ПІДХІД',
    title: 'Ремонт починається з розмови.',
    description: 'Кожен автомобіль і кожне пошкодження — різні. Тому спершу уважно розглядаємо деталі та узгоджуємо подальші дії.',
    advantages: [
      { title: 'Первинний огляд', description: 'Знайомимося з автомобілем та описом проблеми.' },
      { title: 'Узгодження', description: 'Обговорюємо вартість і терміни після огляду.' },
      { title: 'Прозорий процес', description: 'Інформація про етапи ремонту — у вашому кабінеті.' },
    ],
    photo: defaultPhoto,
  },
  contacts: { photo: defaultPhoto },
  footer: { description: 'Кузовний ремонт. Увага до кожної деталі.' },
  weeklyHours: [],
};

const presetFavicons = {
  car: '/brand/car.svg',
  wheel: '/brand/wheel.svg',
  abstract: '/brand/abstract.svg',
};

export function landingFaviconUrl(brand: LandingBrand): string {
  if (brand.favicon !== 'custom') return presetFavicons[brand.favicon] ?? presetFavicons.car;
  const mediaUrl = brand.faviconUrl ?? '';
  return /^\/api\/public\/landing\/media\/[\da-f-]{36}$/i.test(mediaUrl) ? mediaUrl : presetFavicons.car;
}

const weekdays = ['Неділя', 'Понеділок', 'Вівторок', 'Середа', 'Четвер', 'П’ятниця', 'Субота'];

export function formatWeeklyHours(hours: LandingHours[]): { label: string; intervals: string[] }[] {
  if (!hours.length) return [];
  return [1, 2, 3, 4, 5, 6, 0].map(day => ({
    label: weekdays[day],
    intervals: hours.filter(interval => interval.dayOfWeek === day)
      .sort((first, second) => first.start.localeCompare(second.start))
      .map(({ start, end }) => `${start.slice(0, 5)}–${end.slice(0, 5)}`),
  }));
}

/** Groups only consecutive days with identical complete schedules, including days off. */
export function formatCompactWeeklyHours(hours: LandingHours[]): { label: string; accessibleLabel: string; intervals: string[] }[] {
  const daily = formatWeeklyHours(hours);
  const shortNames = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Нд'];
  const groups: { start: number; end: number; intervals: string[] }[] = [];
  daily.forEach((day, index) => {
    const previous = groups.at(-1);
    if (previous && previous.intervals.length === day.intervals.length &&
      previous.intervals.every((interval, i) => interval === day.intervals[i])) {
      previous.end = index;
    } else {
      groups.push({ start: index, end: index, intervals: day.intervals });
    }
  });
  return groups.map(({ start, end, intervals }) => ({
    label: start === end ? shortNames[start] : `${shortNames[start]}–${shortNames[end]}`,
    accessibleLabel: start === end ? daily[start].label : `${daily[start].label} – ${daily[end].label}`,
    intervals,
  }));
}

@Injectable({ providedIn: 'root' })
export class PublicLanding {
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly publishedBrand = signal(defaultLanding.brand);
  private brandLoaded = false;
  private brandRequest?: Subscription;
  readonly brand = this.publishedBrand.asReadonly();
  readonly name = computed(() => this.brand().nameWords.join(''));

  ensureBrand(): void {
    if (!this.brandLoaded && (!this.brandRequest || this.brandRequest.closed)) this.refreshBrand();
  }

  refreshBrand(): void {
    this.brandRequest?.unsubscribe();
    this.brandRequest = this.http.get<LandingBrand>(`${API_BASE_URL}/public/landing/brand`).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: brand => { if (brand?.nameWords?.length) this.acceptBrand(brand); },
      error: () => { this.brandLoaded = false; },
    });
  }

  updatePublishedBrand(brand: LandingBrand): void {
    this.brandRequest?.unsubscribe();
    this.acceptBrand(brand);
  }

  loadContent() {
    return this.http.get<PublicLandingContent>(`${API_BASE_URL}/public/landing`).pipe(
      tap(content => {
        if (!content?.brand?.nameWords?.length || !content.hero || !content.about || !content.contacts
          || !content.footer || !Array.isArray(content.weeklyHours)) {
          throw new Error('Invalid public landing response.');
        }
        this.updatePublishedBrand(content.brand);
      }),
    );
  }

  private acceptBrand(brand: LandingBrand): void {
    this.publishedBrand.set(brand);
    this.brandLoaded = true;
  }
}
