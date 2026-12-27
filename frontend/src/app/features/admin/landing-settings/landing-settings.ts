import { t } from '../../../core/i18n/locale';
import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormControl, NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { finalize } from 'rxjs';
import {
  LandingBrand,
  LandingBrandStyle,
  LandingFavicon,
  PublicLanding,
  formatCompactWeeklyHours,
  landingBrandInLanguage,
  landingFaviconUrl,
} from '../../../core/landing';
import { BrandName } from '../../../shared/brand-name/brand-name';
import { LandingPhoto } from '../../../shared/landing-photo/landing-photo';
import { formatPublicPhone, PublicContactInfo } from '../../../shared/public-contacts/public-contacts';
import { LandingSection, LandingSettingsApi, LandingSettingsData } from './landing-settings-api';

type PhotoSection = 'hero' | 'about' | 'contacts';
type MediaSection = PhotoSection | 'brand';
type MediaDraft = { file: File; url: string } | { file: null; url: null };
interface Feedback {
  kind: 'success' | 'error' | 'conflict';
  text: string;
}

const maxNameWords = 10;
const maxBrandNameLength = 100;
const maxPhotoSize = 5 * 1024 * 1024;
const maxFaviconSize = 512 * 1024;

const limits = {
  word: 40,
  tagline: 100,
  eyebrow: 100,
  title: 180,
  highlight: 100,
  description: 800,
  advantageTitle: 100,
  advantageDescription: 280,
  footer: 300,
};

function textControl(maxLength: number, options: { optional?: boolean; multiline?: boolean; word?: boolean } = {}) {
  return new FormControl('', {
    nonNullable: true,
    validators: control => {
      const value = control.value;
      if (!options.optional && !value.trim()) return { required: true };
      if (value.length > maxLength) return { maxlength: true };
      const text = options.multiline ? value.replace(/\r?\n/g, '') : value;
      if (/\p{Cc}/u.test(text) || (options.word && /\s/u.test(text))) return { characters: true };
      return null;
    },
  });
}

function isMediaSection(section: LandingSection): section is MediaSection {
  return section !== 'footer';
}

@Component({
  imports: [BrandName, LandingPhoto, NgTemplateOutlet, ReactiveFormsModule],
  providers: [PublicContactInfo],
  selector: 'app-landing-settings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrls: ['./landing-settings.scss', './landing-settings-preview.scss'],
  templateUrl: './landing-settings.html',
})
export class LandingSettings {
  protected readonly t = t;
  private readonly api = inject(LandingSettingsApi);
  private readonly publicLanding = inject(PublicLanding);
  private readonly destroyRef = inject(DestroyRef);
  private readonly forms = inject(NonNullableFormBuilder);
  protected readonly contactInfo = inject(PublicContactInfo);
  protected previewPublishedBrand(brand: LandingBrand) {
    return landingBrandInLanguage(brand, this.editingRussian());
  }
  protected readonly formatPhone = formatPublicPhone;

  protected readonly sections: ReadonlyArray<{ key: LandingSection; label: string }> = [
    { key: 'brand', label: t('Бренд і значок вкладки') },
    { key: 'hero', label: t('Перший екран') },
    { key: 'about', label: t('Про нас') },
    { key: 'contacts', label: t('Фото контактів') },
    { key: 'footer', label: t('Текст футера') },
  ];
  protected readonly brandStyles: ReadonlyArray<{ value: LandingBrandStyle; label: string }> = [
    { value: 'dark', label: t('Темний') },
    { value: 'green', label: t('Зелений') },
    { value: 'darkGreen', label: t('Темний, потім зелений') },
    { value: 'greenDark', label: t('Зелений, потім темний') },
  ];
  protected readonly faviconStyles: ReadonlyArray<{ value: LandingFavicon; label: string }> = [
    { value: 'car', label: t('Автомобіль') },
    { value: 'wheel', label: t('Колесо') },
    { value: 'abstract', label: t('Абстрактний знак') },
    { value: 'custom', label: t('Власний значок') },
  ];
  protected readonly limits = limits;
  protected readonly maxNameWords = maxNameWords;
  protected readonly maxBrandNameLength = maxBrandNameLength;
  protected readonly currentYear = new Date().getFullYear();

  protected readonly contentLanguage = signal<'uk' | 'ru'>('uk');
  protected readonly editingRussian = computed(() => this.contentLanguage() === 'ru');

  protected readonly form = this.forms.group({
    brand: this.forms.group({
      nameWords: this.forms.array<FormControl<string>>([], controls =>
        controls.value.join('').length > maxBrandNameLength ? { combinedLength: true } : null,
      ),
      tagline: textControl(limits.tagline, { optional: true }),
      style: this.forms.control<LandingBrandStyle>('dark'),
      favicon: this.forms.control<LandingFavicon>('car'),
      russian: this.forms.group({
        nameWords: this.forms.array<FormControl<string>>([], controls =>
          controls.value.join('').length > maxBrandNameLength ? { combinedLength: true } : null),
        tagline: textControl(limits.tagline, { optional: true }),
      }),
    }),
    hero: this.forms.group({
      eyebrow: textControl(limits.eyebrow),
      title: textControl(limits.title),
      highlight: textControl(limits.highlight, { optional: true }),
      russian: this.forms.group({
        eyebrow: textControl(limits.eyebrow, { optional: true }),
        title: textControl(limits.title, { optional: true }),
        highlight: textControl(limits.highlight, { optional: true }),
        description: textControl(limits.description, { optional: true, multiline: true }),
      }),
      description: textControl(limits.description, { multiline: true }),
      photo: this.createPhotoControls(),
    }),
    about: this.forms.group({
      eyebrow: textControl(limits.eyebrow),
      title: textControl(limits.title),
      description: textControl(limits.description, { multiline: true }),
      russian: this.forms.group({
        eyebrow: textControl(limits.eyebrow, { optional: true }),
        title: textControl(limits.title, { optional: true }),
        description: textControl(limits.description, { optional: true, multiline: true }),
        advantages: this.forms.array(Array.from({ length: 3 }, () => this.forms.group({
          title: textControl(limits.advantageTitle, { optional: true }),
          description: textControl(limits.advantageDescription, { optional: true, multiline: true }),
        }))),
      }),
      advantages: this.forms.array(Array.from({ length: 3 }, () => this.forms.group({
        title: textControl(limits.advantageTitle),
        description: textControl(limits.advantageDescription, { multiline: true }),
      }))),
      photo: this.createPhotoControls(),
    }),
    contacts: this.forms.group({ photo: this.createPhotoControls() }),
    footer: this.forms.group({
      description: textControl(limits.footer, { multiline: true }),
      russian: this.forms.group({ description: textControl(limits.footer, { optional: true, multiline: true }) }),
    }),
  });

  private readonly formEvents = toSignal(this.form.events);
  protected readonly draft = computed(() => {
    this.formEvents();
    return this.form.getRawValue();
  });
  protected readonly brandText = computed(() => this.editingRussian()
    ? this.form.controls.brand.controls.russian.controls : this.form.controls.brand.controls);
  protected readonly heroText = computed(() => this.editingRussian()
    ? this.form.controls.hero.controls.russian.controls : this.form.controls.hero.controls);
  protected readonly aboutText = computed(() => this.editingRussian()
    ? this.form.controls.about.controls.russian.controls : this.form.controls.about.controls);
  protected readonly footerText = computed(() => this.editingRussian()
    ? this.form.controls.footer.controls.russian.controls : this.form.controls.footer.controls);
  protected readonly words = computed(() => this.brandText().nameWords);
  protected readonly advantages = computed(() => this.aboutText().advantages);

  protected readonly previewHero = computed(() => {
    const { russian, ...ukrainian } = this.draft().hero;
    return this.editingRussian() ? {
      ...ukrainian, eyebrow: russian.eyebrow || ukrainian.eyebrow, title: russian.title || ukrainian.title,
      highlight: russian.highlight || ukrainian.highlight, description: russian.description || ukrainian.description,
    } : ukrainian;
  });
  protected readonly previewAbout = computed(() => {
    const { russian, ...ukrainian } = this.draft().about;
    return this.editingRussian() ? {
      ...ukrainian, eyebrow: russian.eyebrow || ukrainian.eyebrow, title: russian.title || ukrainian.title,
      description: russian.description || ukrainian.description,
      advantages: ukrainian.advantages.map((item, index) => ({
        title: russian.advantages[index].title || item.title,
        description: russian.advantages[index].description || item.description,
      })),
    } : ukrainian;
  });
  protected readonly previewFooter = computed(() => {
    const { description, russian } = this.draft().footer;
    return (this.editingRussian() && russian.description) || description;
  });
  protected readonly saved = signal<LandingSettingsData | null>(null);
  protected readonly media = signal<Partial<Record<MediaSection, MediaDraft>>>({});
  protected readonly feedback = signal<Partial<Record<LandingSection, Feedback>>>({});
  protected readonly initialError = signal('');
  protected readonly pending = signal<LandingSection | 'all' | null>(null);
  protected readonly weeklyHours = signal<ReturnType<typeof formatCompactWeeklyHours>>([]);
  readonly saving = computed(() => this.pending() !== null && this.pending() !== 'all');

  protected readonly previewBrand = computed<LandingBrand>(() => landingBrandInLanguage({
    ...this.draft().brand,
    faviconUrl: this.media().brand?.url ?? this.saved()?.brand.faviconUrl ?? null,
  }, this.editingRussian()));
  protected readonly failedFavicon = signal('');
  protected readonly previewFavicon = computed(() => {
    const brand = this.previewBrand();
    if (brand.favicon === 'custom' && !brand.faviconUrl) return '';
    return (brand.favicon === 'custom' && this.media().brand?.url) || landingFaviconUrl(brand);
  });

  constructor() {
    this.load();
    this.destroyRef.onDestroy(() => {
      for (const media of Object.values(this.media())) {
        if (media?.url) URL.revokeObjectURL(media.url);
      }
    });
  }

  hasUnsavedChanges() {
    return this.sections.some(({ key }) => this.hasChanges(key));
  }

  protected hasChanges(section: LandingSection): boolean {
    this.formEvents();
    return this.form.controls[section].dirty || (isMediaSection(section) && !!this.media()[section]);
  }

  protected load(section?: LandingSection): void {
    if (this.pending()) return;
    if (section && this.hasChanges(section)
      && !window.confirm(t('Оновити розділ? Незбережені зміни цього розділу буде втрачено.'))) return;

    this.pending.set(section ?? 'all');
    if (!section) this.initialError.set('');
    this.api.getSettings().pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.pending.set(null)),
    ).subscribe({
      next: settings => {
        if (section) {
          this.applySection(section, settings[section]);
          this.setFeedback(section);
        } else {
          this.saved.set(settings);
          this.resetControls(settings);
        }
      },
      error: (error: HttpErrorResponse) => {
        const message = accessError(error) || t('Не вдалося завантажити налаштування. Спробуйте ще раз.');
        if (section) this.setFeedback(section, { kind: 'conflict', text: message });
        else this.initialError.set(message);
      },
    });
  }

  protected addWord(): void {
    if (this.words().length >= maxNameWords) return;
    this.words().push(textControl(limits.word, { word: true }));
    this.words().markAsDirty();
  }

  protected removeWord(index: number): void {
    if (this.words().length <= (this.editingRussian() ? 0 : 1)) return;
    this.words().removeAt(index);
    this.words().markAsDirty();
  }

  protected photoPreview(section: PhotoSection) {
    const draft = this.media()[section];
    return {
      ...this.draft()[section].photo,
      url: draft ? draft.url : this.saved()?.[section].photo.url ?? null,
      file: draft?.file,
      removed: draft?.file === null,
    };
  }

  protected refreshPreview(section: LandingSection, details: HTMLDetailsElement): void {
    if (!details.open) return;
    if (section === 'contacts' || section === 'footer') this.contactInfo.load();
    if (section === 'contacts') {
      this.api.getWeeklyHours().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: hours => this.weeklyHours.set(formatCompactWeeklyHours(hours)),
        error: () => this.weeklyHours.set([]),
      });
    }
  }

  protected chooseFile(section: MediaSection, input: HTMLInputElement): void {
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;

    const favicon = section === 'brand';
    const hasAllowedType = favicon
      ? file.type === 'image/png' || (!file.type && /\.png$/i.test(file.name))
      : ['image/jpeg', 'image/png', 'image/webp'].includes(file.type)
        || (!file.type && /\.(jpe?g|png|webp)$/i.test(file.name));
    if (!file.size || file.size > (favicon ? maxFaviconSize : maxPhotoSize) || !hasAllowedType) {
      this.setFeedback(section, {
        kind: 'error',
        text: favicon ? t('Виберіть файл PNG до 512 КіБ.') : t('Виберіть файл JPEG, PNG або WebP до 5 МіБ.'),
      });
      return;
    }

    this.setMedia(section, { file, url: URL.createObjectURL(file) });
    this.clearFeedbackUnlessConflicted(section);
  }

  protected removePhoto(section: PhotoSection): void {
    this.setMedia(section, this.saved()?.[section].photo.url ? { file: null, url: null } : undefined);
    this.clearFeedbackUnlessConflicted(section);
  }

  protected clearFaviconFile(): void {
    this.setMedia('brand');
    this.clearFeedbackUnlessConflicted('brand');
  }

  protected discard(section: LandingSection): void {
    const saved = this.saved()?.[section];
    if (saved) this.applySection(section, saved);
    this.clearFeedbackUnlessConflicted(section);
  }

  protected save(section: LandingSection): void {
    const saved = this.saved()?.[section];
    if (!saved || this.pending() || this.feedback()[section]?.kind === 'conflict' || !this.hasChanges(section)) return;

    const form = this.form.controls[section];
    form.markAllAsTouched();
    if (form.invalid) {
      this.setFeedback(section, { kind: 'error', text: t('Перевірте виділені поля.') });
      return;
    }
    const brand = this.previewBrand();
    if (section === 'brand' && brand.favicon === 'custom' && !brand.faviconUrl) {
      this.setFeedback(section, { kind: 'error', text: t('Додайте PNG-файл власного значка.') });
      return;
    }
    const media = isMediaSection(section) ? this.media()[section] : undefined;
    const file = section === 'brand' && brand.favicon !== 'custom' ? undefined : media?.file ?? undefined;
    this.pending.set(section);
    this.setFeedback(section);

    this.api.save(section, { ...form.getRawValue(), version: saved.version }, file, media?.file === null).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.pending.set(null)),
    ).subscribe({
      next: updated => {
        this.applySection(section, updated);
        this.setFeedback(section, { kind: 'success', text: t('Зміни збережено й опубліковано.') });
        const published = this.saved();
        if (section === 'brand' && published) this.publicLanding.updatePublishedBrand(published.brand);
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 409) {
          this.setFeedback(section, {
            kind: 'conflict',
            text: t('Цей розділ уже змінили. Оновіть його перед збереженням.'),
          });
          return;
        }
        const detail = error.status === 400 || error.status === 422 ? error.error?.detail : undefined;
        this.setFeedback(section, {
          kind: 'error',
          text: accessError(error) || (typeof detail === 'string' && detail
            ? detail
            : t('Не вдалося зберегти зміни. Спробуйте ще раз.')),
        });
      },
    });
  }

  private createPhotoControls() {
    return this.forms.group({ positionX: 50, positionY: 50 });
  }

  private setMedia(section: MediaSection, draft?: MediaDraft): void {
    const previousUrl = this.media()[section]?.url;
    if (previousUrl) URL.revokeObjectURL(previousUrl);
    this.media.update(media => ({ ...media, [section]: draft }));
  }

  private setFeedback(section: LandingSection, feedback?: Feedback): void {
    if (feedback?.kind === 'error' && this.feedback()[section]?.kind === 'conflict') return;
    this.feedback.update(items => ({ ...items, [section]: feedback }));
  }

  private clearFeedbackUnlessConflicted(section: LandingSection): void {
    if (this.feedback()[section]?.kind !== 'conflict') this.setFeedback(section);
  }

  private applySection<Section extends LandingSection>(section: Section, data: LandingSettingsData[Section]): void {
    this.saved.update(previous => previous ? { ...previous, [section]: data } : previous);
    this.resetControls({ [section]: data });
    if (isMediaSection(section)) this.setMedia(section);
  }

  private resetControls(settings: Partial<LandingSettingsData>): void {
    const { brand, hero, about, contacts, footer } = settings;
    if (brand) {
      const { nameWords, russian } = this.form.controls.brand.controls;
      for (const [control, names] of [[nameWords, brand.nameWords], [russian.controls.nameWords, brand.russian?.nameWords ?? []]] as const) {
        while (control.length > names.length) control.removeAt(control.length - 1);
        while (control.length < names.length) control.push(textControl(limits.word, { word: true }));
      }
      this.form.controls.brand.reset({ ...brand, russian: brand.russian ?? undefined });
    }
    if (hero) this.form.controls.hero.reset({ ...hero, russian: hero.russian ?? undefined });
    if (about) this.form.controls.about.reset({ ...about, russian: about.russian ?? undefined });
    if (contacts) this.form.controls.contacts.reset(contacts);
    if (footer) this.form.controls.footer.reset({ ...footer, russian: footer.russian ?? undefined });
  }
}

function accessError(error: HttpErrorResponse): string {
  return error.status === 401 || error.status === 403 ? t('Доступ заборонено або сесію завершено.') : '';
}
