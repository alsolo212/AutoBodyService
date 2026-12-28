import { t } from '../../core/i18n/locale';
import { HttpErrorResponse } from '@angular/common/http';
import { NgTemplateOutlet } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { finalize, from, switchMap } from 'rxjs';
import { AuthService } from '../../core/auth';
import { Language, prepareLanguage } from '../../core/i18n/locale';
import { OwnProfile, ProfileService } from '../../core/profile';
import { nameValidator, phoneValidator } from '../auth/auth-validation';
import { AccountShell } from '../appointments/account-shell/account-shell';
import { AdminShell } from '../../layout/admin-shell/admin-shell';
import { PasswordForm } from './password-form';

@Component({ selector: 'app-profile', imports: [NgTemplateOutlet, RouterLink, ReactiveFormsModule, PasswordForm, AccountShell, AdminShell], template: `
@if (isAdminArea) { <app-admin-shell><div class="profile-main profile-main--admin"><ng-container [ngTemplateOutlet]="content" /></div></app-admin-shell> }
@else { <app-account-shell><ng-container [ngTemplateOutlet]="content" /></app-account-shell> }
<ng-template #content>@if (isAdminArea) { <nav class="breadcrumbs" [attr.aria-label]="t('Шлях сторінки')"><a routerLink="/admin">{{ t('Панель керування') }}</a><span aria-hidden="true">/</span><span aria-current="page">{{ t('Мій профіль') }}</span></nav> }@else { <p class="eyebrow"><span class="eyebrow__line"></span> {{ t('ОСОБИСТИЙ КАБІНЕТ') }}</p> }<h1 [class.workspace-page-title]="isAdminArea">{{ t('Мій профіль') }}</h1><p class="profile-intro" [class.workspace-page-intro]="isAdminArea">{{ t('Керуйте особистими даними та паролем.') }}</p>
@if (loading()) { <p role="status">{{ t('Завантажуємо профіль…') }}</p> }
@else if (loadError()) { <div class="auth-alert" role="alert">{{ loadError() }}</div><button class="button button--secondary" type="button" (click)="load()">{{ t('Спробувати ще раз') }}</button> }
@else if (profile(); as item) {
  <section class="profile-panel" [class.workspace-first-section]="isAdminArea" aria-labelledby="personal-details"><h2 id="personal-details">{{ t('Особисті дані') }}</h2>
  @if (saveError()) { <div class="auth-alert" role="alert">{{ saveError() }}</div> }
  @if (saved()) { <div class="profile-success" role="status">{{ t('Ім’я збережено.') }}</div> }
  <form class="profile-form" [formGroup]="form" (ngSubmit)="save()" novalidate>
    <div class="field"><label class="field__label" for="profile-name">{{ t('Ім’я') }}</label><input class="field__input" id="profile-name" formControlName="name" autocomplete="name" maxlength="200" [attr.aria-invalid]="nameInvalid()" [attr.aria-describedby]="nameInvalid() ? 'profile-name-error' : null" />@if (nameInvalid()) { <p class="field__error" id="profile-name-error">{{ t('Вкажіть ім’я (не більше 200 символів).') }}</p> }</div>
    <div class="field"><span class="field__label">{{ t('Номер телефону') }}</span><p class="profile-phone">{{ item.phone }}</p></div>
    <button class="button button--primary" type="submit" [disabled]="saving()">{{ saving() ? t('Зберігаємо…') : t('Зберегти ім’я') }}</button>
  </form></section>
  <section class="profile-panel" aria-labelledby="phone-heading"><h2 id="phone-heading">{{ t('Зміна номера телефону') }}</h2><p>{{ t('Підтвердіть зміну поточним паролем. Після збереження новий номер стане логіном для входу. Інші активні сеанси завершаться.') }}</p>
    <form class="profile-form" [formGroup]="phoneForm" (ngSubmit)="changePhone()" novalidate>
      @if (phoneError()) { <div class="auth-alert" role="alert">{{ phoneError() }}</div> }
      @if (phoneSaved()) { <div class="profile-success" role="status">{{ t('Номер телефону змінено.') }}</div> }
      <div class="field"><label class="field__label" for="new-phone">{{ t('Новий номер телефону') }}</label><input class="field__input" id="new-phone" type="tel" autocomplete="tel" maxlength="32" formControlName="newPhone" [attr.aria-invalid]="phoneInvalid('newPhone')" [attr.aria-describedby]="phoneInvalid('newPhone') ? 'new-phone-error' : null" />@if (phoneInvalid('newPhone')) { <p class="field__error" id="new-phone-error">{{ t('Введіть номер: +380 і 9 цифр або 0 та ще 9 цифр.') }}</p> }</div>
      <div class="field"><label class="field__label" for="phone-password">{{ t('Пароль для підтвердження') }}</label><input class="field__input" id="phone-password" type="password" autocomplete="current-password" maxlength="256" formControlName="currentPassword" [attr.aria-invalid]="phoneInvalid('currentPassword')" [attr.aria-describedby]="phoneInvalid('currentPassword') ? 'phone-password-error' : null" />@if (phoneInvalid('currentPassword')) { <p class="field__error" id="phone-password-error">{{ t('Введіть поточний пароль.') }}</p> }</div>
      <button class="button button--primary" type="submit" [disabled]="auth.passwordChanging()">{{ phoneSaving() ? t('Зберігаємо…') : t('Змінити номер') }}</button>
    </form></section>
  <section class="profile-panel" aria-labelledby="password-heading"><h2 id="password-heading">{{ t('Зміна пароля') }}</h2><p>{{ t('Після зміни пароля інші активні сеанси завершаться.') }}</p><app-password-form /></section>
  <section class="profile-panel" aria-labelledby="profile-language-heading">
    <h2 id="profile-language-heading">{{ t('Мова інтерфейсу') }}</h2>
    <form class="profile-form" [formGroup]="languageForm" (ngSubmit)="saveLanguage()">
      <div class="field">
        <label class="field__label" for="profile-language">{{ t('Вибір мови') }}</label>
        <select class="field__input" id="profile-language" formControlName="language" [attr.disabled]="languageSaving() ? '' : null">
          <option value="uk" lang="uk">Українська</option>
          <option value="ru" lang="ru">Русский</option>
        </select>
      </div>
      @if (languageError()) { <p class="auth-alert" role="alert">{{ languageError() }}</p> }
      <button class="button button--primary" type="submit" [disabled]="languageSaving() || languageForm.controls.language.value === (item.language ?? 'uk')">{{ t('Зберегти мову') }}</button>
    </form>
  </section>
}
</ng-template>` })
export class Profile {
  protected readonly t = t;
  private readonly fb = inject(NonNullableFormBuilder); private readonly profiles = inject(ProfileService);
  readonly auth = inject(AuthService);
  readonly isAdminArea = inject(ActivatedRoute).snapshot.data['area'] === 'admin';
  readonly profile = signal<OwnProfile | null>(null); readonly loading = signal(false); readonly loadError = signal('');
  readonly saving = signal(false); readonly saved = signal(false); readonly saveError = signal('');
  readonly form = this.fb.group({ name: ['', [nameValidator, Validators.maxLength(200)]] });
  readonly phoneForm = this.fb.group({ newPhone: ['', [Validators.required, phoneValidator]], currentPassword: ['', [Validators.required, Validators.maxLength(256)]] });
  readonly phoneSaving = signal(false); readonly phoneSaved = signal(false); readonly phoneError = signal('');
  readonly languageForm = this.fb.group({ language: this.fb.control<Language>('uk') });
  readonly languageSaving = signal(false);
  readonly languageError = signal('');
  constructor() { this.load(); }

  saveLanguage() {
    const { language } = this.languageForm.getRawValue();
    const revision = this.auth.sessionVersion();
    if (this.languageSaving() || language === (this.profile()?.language ?? 'uk')) return;
    this.languageSaving.set(true);
    this.languageError.set('');
    from(prepareLanguage(language)).pipe(
      switchMap(() => this.profiles.updateLanguage(language)),
      finalize(() => this.languageSaving.set(false)),
    ).subscribe({
      next: () => {
        this.auth.applySavedLanguage(language, revision);
        this.profile.update(profile => profile ? { ...profile, language } : profile);
      },
      error: () => this.languageError.set(t('Не вдалося зберегти мову. Спробуйте ще раз.')),
    });
  }
  nameInvalid() { return this.form.controls.name.touched && this.form.controls.name.invalid; }
  phoneInvalid(name: 'newPhone' | 'currentPassword') { const field = this.phoneForm.controls[name]; return field.touched && field.invalid; }
  changePhone() {
    const profile = this.profile();
    if (!profile || this.auth.passwordChanging()) return;
    this.phoneForm.markAllAsTouched(); if (this.phoneForm.invalid) return;
    const { newPhone, currentPassword } = this.phoneForm.getRawValue();
    this.phoneSaving.set(true); this.phoneSaved.set(false); this.phoneError.set('');
    this.auth.changePhone(profile.phone, newPhone, currentPassword).pipe(finalize(() => this.phoneSaving.set(false))).subscribe({
      next: ({ phone }) => { this.profile.update(value => value ? { ...value, phone } : value); this.phoneForm.reset(); this.phoneSaved.set(true); },
      error: (error: unknown) => {
        const response = error instanceof HttpErrorResponse ? error : null;
        this.phoneError.set(response?.status === 401 ? t('Сесію завершено. Увійдіть знову.') : response?.status === 429 ? t('Забагато спроб. Зачекайте та спробуйте ще раз.') : response?.error?.type === 'phone-taken' ? t('Цей номер уже використовується іншим обліковим записом.') : response?.error?.type === 'invalid-password' ? t('Невірний поточний пароль або обліковий запис тимчасово заблоковано.') : response?.error?.type === 'invalid-phone' ? t('Перевірте новий номер: він має бути правильним і відрізнятися від поточного.') : response?.status === 409 ? t('Дані облікового запису змінилися. Оновіть сторінку та повторіть спробу.') : t('Не вдалося змінити номер. Перевірте з’єднання та спробуйте ще раз.'));
      },
    });
  }
  load() {
    this.loading.set(true); this.loadError.set('');
    this.profiles.get().pipe(finalize(() => this.loading.set(false))).subscribe({
      next: profile => { this.profile.set(profile); this.form.setValue({ name: profile.name }); this.languageForm.setValue({ language: profile.language ?? 'uk' }); },
      error: (error: unknown) => this.loadError.set(error instanceof HttpErrorResponse && error.status === 401 ? t('Сесію завершено. Увійдіть знову.') : t('Не вдалося завантажити профіль. Перевірте з’єднання.')),
    });
  }
  save() {
    if (this.saving()) return;
    this.form.markAllAsTouched(); if (this.form.invalid) return;
    const name = this.form.getRawValue().name.trim();
    this.saving.set(true); this.saved.set(false); this.saveError.set('');
    this.profiles.updateName(name).pipe(finalize(() => this.saving.set(false))).subscribe({
      next: () => { this.profile.update(profile => profile ? { ...profile, name } : profile); this.form.setValue({ name }); this.saved.set(true); this.auth.session.update(session => session ? { ...session, name } : session); },
      error: (error: unknown) => this.saveError.set(error instanceof HttpErrorResponse && error.status === 401 ? t('Сесію завершено. Увійдіть знову.') : error instanceof HttpErrorResponse && error.status === 409 ? t('Дані змінилися. Оновіть сторінку та спробуйте ще раз.') : error instanceof HttpErrorResponse && error.status === 400 ? t('Не вдалося зберегти ім’я. Перевірте введені дані.') : t('Не вдалося зберегти ім’я. Перевірте з’єднання та спробуйте ще раз.')),
    });
  }
}
