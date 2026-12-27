import { t } from './i18n/locale';
import { HttpClient } from '@angular/common/http';
import { computed, DestroyRef, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription, tap } from 'rxjs';
import { API_BASE_URL } from './api-config';
import { language, localizedText } from './i18n/locale';

export type LandingBrandStyle = 'dark' | 'green' | 'darkGreen' | 'greenDark';
export type LandingFavicon = 'car' | 'wheel' | 'abstract' | 'custom';

export interface LandingBrand {
  nameWords: string[];
  tagline: string;
  style: LandingBrandStyle;
  favicon: LandingFavicon;
  faviconUrl: string | null;
  russian?: Partial<Pick<LandingBrand, 'nameWords' | 'tagline'>> | null;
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
  russian?: Partial<Pick<LandingHero, 'eyebrow' | 'title' | 'highlight' | 'description'>> | null;
  description: string;
  photo: LandingPhotoData;
}

export interface LandingAbout {
  eyebrow: string;
  title: string;
  description: string;
  advantages: { title: string; description: string }[];
  russian?: Partial<Pick<LandingAbout, 'eyebrow' | 'title' | 'description' | 'advantages'>> | null;
  photo: LandingPhotoData;
}

export interface LandingContacts {
  photo: LandingPhotoData;
}

export interface LandingFooter {
  description: string;
  russian?: { description?: string } | null;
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

export function landingBrandInLanguage(brand: LandingBrand, russian = language() === 'ru'): LandingBrand {
  if (!russian || !brand.russian) return brand;
  return {
    ...brand,
    nameWords: brand.russian.nameWords?.length ? brand.russian.nameWords : brand.nameWords,
    tagline: brand.russian.tagline?.trim() || brand.tagline,
  };
}

export function landingInLanguage(content: PublicLandingContent): PublicLandingContent {
  if (language() !== 'ru') return content;
  const { hero, about, footer } = content;
  return {
    ...content,
    brand: landingBrandInLanguage(content.brand),
    hero: {
      ...hero,
      eyebrow: localizedText(hero.eyebrow, hero.russian?.eyebrow),
      title: localizedText(hero.title, hero.russian?.title),
      highlight: localizedText(hero.highlight, hero.russian?.highlight),
      description: localizedText(hero.description, hero.russian?.description),
    },
    about: {
      ...about,
      eyebrow: localizedText(about.eyebrow, about.russian?.eyebrow),
      title: localizedText(about.title, about.russian?.title),
      description: localizedText(about.description, about.russian?.description),
      advantages: about.advantages.map((item, index) => ({
        title: localizedText(item.title, about.russian?.advantages?.[index]?.title),
        description: localizedText(item.description, about.russian?.advantages?.[index]?.description),
      })),
    },
    footer: { ...footer, description: localizedText(footer.description, footer.russian?.description) },
  };
}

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
    label: t(weekdays[day]),
    intervals: hours.filter(interval => interval.dayOfWeek === day)
      .sort((first, second) => first.start.localeCompare(second.start))
      .map(({ start, end }) => `${start.slice(0, 5)}–${end.slice(0, 5)}`),
  }));
}

/** Groups only consecutive days with identical complete schedules, including days off. */
export function formatCompactWeeklyHours(hours: LandingHours[]): { label: string; accessibleLabel: string; intervals: string[] }[] {
  const daily = formatWeeklyHours(hours);
  const shortNames = [t('Пн'), t('Вт'), t('Ср'), t('Чт'), t('Пт'), t('Сб'), t('Нд')];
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
    label: start === end ? t(shortNames[start]) : `${t(shortNames[start])}–${t(shortNames[end])}`,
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
  readonly brand = computed(() => landingBrandInLanguage(this.publishedBrand()));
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
