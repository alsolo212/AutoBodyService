import { HttpErrorResponse } from '@angular/common/http';
import { NgTemplateOutlet } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService } from '../../core/auth';
import { OwnProfile, ProfileService } from '../../core/profile';
import { nameValidator, phoneValidator } from '../auth/auth-validation';
import { AccountShell } from '../appointments/account-shell/account-shell';
import { AdminShell } from '../../layout/admin-shell/admin-shell';
import { PasswordForm } from './password-form';

@Component({ selector: 'app-profile', imports: [NgTemplateOutlet, RouterLink, ReactiveFormsModule, PasswordForm, AccountShell, AdminShell], template: `
@if (isAdminArea) { <app-admin-shell><div class="profile-main profile-main--admin"><ng-container [ngTemplateOutlet]="content" /></div></app-admin-shell> }
@else { <app-account-shell><ng-container [ngTemplateOutlet]="content" /></app-account-shell> }
<ng-template #content>@if (isAdminArea) { <nav class="breadcrumbs" aria-label="Шлях сторінки"><a routerLink="/admin">Панель керування</a><span aria-hidden="true">/</span><span aria-current="page">Мій профіль</span></nav> }@else { <p class="eyebrow"><span class="eyebrow__line"></span> ОСОБИСТИЙ КАБІНЕТ</p> }<h1 [class.workspace-page-title]="isAdminArea">Мій профіль</h1><p class="profile-intro" [class.workspace-page-intro]="isAdminArea">Керуйте особистими даними та паролем.</p>
@if (loading()) { <p role="status">Завантажуємо профіль…</p> }
@else if (loadError()) { <div class="auth-alert" role="alert">{{ loadError() }}</div><button class="button button--secondary" type="button" (click)="load()">Спробувати ще раз</button> }
@else if (profile(); as item) {
  <section class="profile-panel" [class.workspace-first-section]="isAdminArea" aria-labelledby="personal-details"><h2 id="personal-details">Особисті дані</h2>
  @if (saveError()) { <div class="auth-alert" role="alert">{{ saveError() }}</div> }
  @if (saved()) { <div class="profile-success" role="status">Ім’я збережено.</div> }
  <form class="profile-form" [formGroup]="form" (ngSubmit)="save()" novalidate>
    <div class="field"><label class="field__label" for="profile-name">Ім’я</label><input class="field__input" id="profile-name" formControlName="name" autocomplete="name" maxlength="200" [attr.aria-invalid]="nameInvalid()" [attr.aria-describedby]="nameInvalid() ? 'profile-name-error' : null" />@if (nameInvalid()) { <p class="field__error" id="profile-name-error">Вкажіть ім’я (не більше 200 символів).</p> }</div>
    <div class="field"><span class="field__label">Номер телефону</span><p class="profile-phone">{{ item.phone }}</p></div>
    <button class="button button--primary" type="submit" [disabled]="saving()">{{ saving() ? 'Зберігаємо…' : 'Зберегти ім’я' }}</button>
  </form></section>
  <section class="profile-panel" aria-labelledby="phone-heading"><h2 id="phone-heading">Зміна номера телефону</h2><p>Підтвердіть зміну поточним паролем. Після збереження новий номер стане логіном для входу. Інші активні сеанси завершаться.</p>
    <form class="profile-form" [formGroup]="phoneForm" (ngSubmit)="changePhone()" novalidate>
      @if (phoneError()) { <div class="auth-alert" role="alert">{{ phoneError() }}</div> }
      @if (phoneSaved()) { <div class="profile-success" role="status">Номер телефону змінено.</div> }
      <div class="field"><label class="field__label" for="new-phone">Новий номер телефону</label><input class="field__input" id="new-phone" type="tel" autocomplete="tel" maxlength="32" formControlName="newPhone" [attr.aria-invalid]="phoneInvalid('newPhone')" [attr.aria-describedby]="phoneInvalid('newPhone') ? 'new-phone-error' : null" />@if (phoneInvalid('newPhone')) { <p class="field__error" id="new-phone-error">Вкажіть номер у форматі +380 або 0XXXXXXXXX.</p> }</div>
      <div class="field"><label class="field__label" for="phone-password">Пароль для підтвердження</label><input class="field__input" id="phone-password" type="password" autocomplete="current-password" maxlength="256" formControlName="currentPassword" [attr.aria-invalid]="phoneInvalid('currentPassword')" [attr.aria-describedby]="phoneInvalid('currentPassword') ? 'phone-password-error' : null" />@if (phoneInvalid('currentPassword')) { <p class="field__error" id="phone-password-error">Введіть поточний пароль.</p> }</div>
      <button class="button button--primary" type="submit" [disabled]="auth.passwordChanging()">{{ phoneSaving() ? 'Зберігаємо…' : 'Змінити номер' }}</button>
    </form></section>
  <section class="profile-panel" aria-labelledby="password-heading"><h2 id="password-heading">Зміна пароля</h2><p>Після зміни пароля інші активні сеанси завершаться.</p><app-password-form /></section>
}
</ng-template>` })
export class Profile {
  private readonly fb = inject(NonNullableFormBuilder); private readonly profiles = inject(ProfileService);
  readonly auth = inject(AuthService);
  readonly isAdminArea = inject(ActivatedRoute).snapshot.data['area'] === 'admin';
  readonly profile = signal<OwnProfile | null>(null); readonly loading = signal(false); readonly loadError = signal('');
  readonly saving = signal(false); readonly saved = signal(false); readonly saveError = signal('');
  readonly form = this.fb.group({ name: ['', [nameValidator, Validators.maxLength(200)]] });
  readonly phoneForm = this.fb.group({ newPhone: ['', [Validators.required, phoneValidator]], currentPassword: ['', [Validators.required, Validators.maxLength(256)]] });
  readonly phoneSaving = signal(false); readonly phoneSaved = signal(false); readonly phoneError = signal('');
  constructor() { this.load(); }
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
        this.phoneError.set(response?.status === 401 ? 'Сесію завершено. Увійдіть знову.' : response?.status === 429 ? 'Забагато спроб. Зачекайте та спробуйте ще раз.' : response?.error?.type === 'phone-taken' ? 'Цей номер уже використовується іншим обліковим записом.' : response?.error?.type === 'invalid-password' ? 'Невірний поточний пароль або обліковий запис тимчасово заблоковано.' : response?.error?.type === 'invalid-phone' ? 'Перевірте новий номер: він має бути правильним і відрізнятися від поточного.' : response?.status === 409 ? 'Дані облікового запису змінилися. Оновіть сторінку та повторіть спробу.' : 'Не вдалося змінити номер. Перевірте з’єднання та спробуйте ще раз.');
      },
    });
  }
  load() {
    this.loading.set(true); this.loadError.set('');
    this.profiles.get().pipe(finalize(() => this.loading.set(false))).subscribe({
      next: profile => { this.profile.set(profile); this.form.setValue({ name: profile.name }); },
      error: (error: unknown) => this.loadError.set(error instanceof HttpErrorResponse && error.status === 401 ? 'Сесію завершено. Увійдіть знову.' : 'Не вдалося завантажити профіль. Перевірте з’єднання.'),
    });
  }
  save() {
    if (this.saving()) return;
    this.form.markAllAsTouched(); if (this.form.invalid) return;
    const name = this.form.getRawValue().name.trim();
    this.saving.set(true); this.saved.set(false); this.saveError.set('');
    this.profiles.updateName(name).pipe(finalize(() => this.saving.set(false))).subscribe({
      next: () => { this.profile.update(profile => profile ? { ...profile, name } : profile); this.form.setValue({ name }); this.saved.set(true); this.auth.session.update(session => session ? { ...session, name } : session); },
      error: (error: unknown) => this.saveError.set(error instanceof HttpErrorResponse && error.status === 401 ? 'Сесію завершено. Увійдіть знову.' : error instanceof HttpErrorResponse && error.status === 409 ? 'Дані змінилися. Оновіть сторінку та спробуйте ще раз.' : error instanceof HttpErrorResponse && error.status === 400 ? 'Не вдалося зберегти ім’я. Перевірте введені дані.' : 'Не вдалося зберегти ім’я. Перевірте з’єднання та спробуйте ще раз.'),
    });
  }
}
