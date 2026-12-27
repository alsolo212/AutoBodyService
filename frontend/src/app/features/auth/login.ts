import { t } from '../../core/i18n/locale';
import { BrandName } from '../../shared/brand-name/brand-name';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService, bookingReturn, destination } from '../../core/auth';
import { phoneValidator } from './auth-validation';

@Component({
  selector: 'app-login', imports: [BrandName, ReactiveFormsModule, RouterLink],
  template: `
  <div class="auth-page"><header class="auth-header"><a class="brand" routerLink="/"><app-brand-name [homeLink]="true" /></a><a class="auth-back" routerLink="/">{{ t('← На головну') }}</a></header>
  <main class="auth-main"><div class="auth-card"><p class="eyebrow"><span class="eyebrow__line"></span> {{ t('ОСОБИСТИЙ КАБІНЕТ') }}</p><h1>{{ t('Вітаємо знову.') }}</h1><p class="auth-intro">{{ t('Увійдіть, щоб переглядати свої записи та перебіг ремонту.') }}</p>
  @if (error()) { <div class="auth-alert" role="alert">{{ error() }}</div> }
  <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
    <div class="field"><label class="field__label" for="login-phone">{{ t('Номер телефону') }}</label><input class="field__input" id="login-phone" formControlName="phone" type="tel" autocomplete="tel" inputmode="tel" placeholder="+380" [attr.aria-invalid]="invalid('phone')" aria-describedby="login-phone-help" /><p id="login-phone-help" [class.field__error]="invalid('phone')" class="field__hint">{{ invalid('phone') ? t('Введіть коректний номер України.') : t('Наприклад, +380 та 9 цифр номера.') }}</p></div>
    <div class="field"><div class="auth-label-row"><label class="field__label" for="login-password">{{ t('Пароль') }}</label><a routerLink="/forgot-password">{{ t('Забули пароль?') }}</a></div><div class="password-input"><input class="field__input" id="login-password" formControlName="password" [type]="showPassword() ? 'text' : 'password'" autocomplete="current-password" [attr.aria-invalid]="invalid('password')" [attr.aria-describedby]="invalid('password') ? 'login-password-error' : null" /><button class="password-toggle" type="button" (click)="showPassword.update(value => !value)" [attr.aria-label]="showPassword() ? t('Приховати пароль') : t('Показати пароль')" [attr.aria-pressed]="showPassword()" aria-controls="login-password"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><path d="M2 12s3.5-6 10-6 10 6 10 6-3.5 6-10 6S2 12 2 12Z"/><circle cx="12" cy="12" r="3"/></svg></button></div>@if (invalid('password')) { <p class="field__error" id="login-password-error">{{ t('Введіть пароль.') }}</p> }</div>
    <button class="button button--primary auth-submit" type="submit" [disabled]="loading()">{{ loading() ? t('Входимо…') : t('Увійти') }} <span aria-hidden="true">↗</span></button>
  </form><p class="auth-switch">{{ t('Ще не маєте облікового запису?') }} <a routerLink="/register" [queryParams]="booking ? { returnTo: '/account/book' } : {}">{{ t('Зареєструватися') }}</a></p></div></main></div>`
})
export class Login {
  protected readonly t = t;
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly showPassword = signal(false);
  readonly loading = signal(false);
  private readonly route = inject(ActivatedRoute);
  readonly booking = bookingReturn(this.route.snapshot.queryParamMap.get('returnTo'));
  readonly error = signal(this.route.snapshot.queryParamMap.get('session') === 'unavailable' ? t('Не вдалося перевірити сесію. Перевірте з’єднання та спробуйте ще раз.') : '');
  readonly form = this.fb.group({ phone: ['', [Validators.required, phoneValidator]], password: ['', [Validators.required, Validators.maxLength(256)]] });
  invalid(name: 'phone' | 'password') { const field = this.form.controls[name]; return field.touched && field.invalid; }
  submit() {
    if (this.loading()) return;
    this.form.markAllAsTouched();
    if (this.form.invalid) return;
    this.error.set(''); this.loading.set(true);
    this.auth.login(this.form.getRawValue()).pipe(finalize(() => this.loading.set(false))).subscribe({
      next: session => void this.router.navigateByUrl(destination(session, this.booking)),
      error: (error: unknown) => this.error.set(error instanceof HttpErrorResponse && error.status === 401 ? t('Невірний номер телефону або пароль.') : error instanceof HttpErrorResponse && error.status === 429 ? t('Забагато спроб. Зачекайте та спробуйте ще раз.') : t('Не вдалося виконати вхід. Перевірте з’єднання та спробуйте ще раз.')),
    });
  }
}
