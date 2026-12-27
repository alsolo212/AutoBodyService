import { t } from '../../core/i18n/locale';
import { BrandName } from '../../shared/brand-name/brand-name';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, finalize, of, switchMap } from 'rxjs';
import { AuthService, bookingReturn, destination } from '../../core/auth';
import { nameValidator, passwordValidator, passwordsMatch, phoneValidator } from './auth-validation';

@Component({ selector: 'app-register', imports: [BrandName, ReactiveFormsModule, RouterLink], template: `
<div class="auth-page"><header class="auth-header"><a class="brand" routerLink="/"><app-brand-name [homeLink]="true" /></a><a class="auth-back" routerLink="/">{{ t('← На головну') }}</a></header>
<main class="auth-main"><div class="auth-card"><p class="eyebrow"><span class="eyebrow__line"></span> {{ t('ОСОБИСТИЙ КАБІНЕТ') }}</p><h1>{{ t('Створіть обліковий запис.') }}</h1><p class="auth-intro">{{ t('Вкажіть свої дані, щоб користуватися особистим кабінетом.') }}</p>
@if (success()) { <div class="auth-success" role="status"><strong>{{ t('Запит прийнято.') }}</strong><p>{{ t('Якщо облікового запису з цим номером ще немає, його створено. Тепер ви можете увійти. Якщо не вдається увійти, зверніться до персоналу СТО.') }}</p><a class="button button--primary" routerLink="/login" [queryParams]="booking ? { returnTo: '/account/book' } : {}">{{ t('Перейти до входу ↗') }}</a></div> }
@else {
@if (error()) { <div class="auth-alert" role="alert">{{ error() }}</div> }
<form [formGroup]="form" (ngSubmit)="submit()" novalidate>
<div class="field"><label class="field__label" for="register-name">{{ t('Ім’я') }}</label><input class="field__input" id="register-name" formControlName="name" autocomplete="name" maxlength="200" [attr.aria-invalid]="invalid('name')" [attr.aria-describedby]="invalid('name') ? 'register-name-error' : null" />@if (invalid('name')) { <p class="field__error" id="register-name-error">{{ t('Вкажіть ім’я.') }}</p> }</div>
<div class="field"><label class="field__label" for="register-phone">{{ t('Номер телефону') }}</label><input class="field__input" id="register-phone" formControlName="phone" type="tel" autocomplete="tel" inputmode="tel" placeholder="+380" [attr.aria-invalid]="invalid('phone')" aria-describedby="register-phone-help" /><p id="register-phone-help" [class.field__error]="invalid('phone')" class="field__hint">{{ invalid('phone') ? t('Введіть коректний номер України.') : t('Наприклад, +380 та 9 цифр номера.') }}</p></div>
<div class="field"><label class="field__label" for="register-password">{{ t('Пароль') }}</label><div class="password-input"><input class="field__input" id="register-password" formControlName="password" [type]="showPassword() ? 'text' : 'password'" autocomplete="new-password" [attr.aria-invalid]="invalid('password')" aria-describedby="password-help" /><button class="password-toggle" type="button" (click)="showPassword.update(value => !value)" [attr.aria-label]="showPassword() ? t('Приховати пароль') : t('Показати пароль')" [attr.aria-pressed]="showPassword()" aria-controls="register-password"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><path d="M2 12s3.5-6 10-6 10 6 10 6-3.5 6-10 6S2 12 2 12Z"/><circle cx="12" cy="12" r="3"/></svg></button></div><p id="password-help" [class.field__error]="invalid('password')" class="field__hint">{{ t('Щонайменше 12 символів: великі й малі латинські літери, цифра та спеціальний символ.') }}</p></div>
<div class="field"><label class="field__label" for="register-confirm">{{ t('Повторіть пароль') }}</label><div class="password-input"><input class="field__input" id="register-confirm" formControlName="confirmPassword" [type]="showConfirmPassword() ? 'text' : 'password'" autocomplete="new-password" [attr.aria-invalid]="confirmInvalid()" [attr.aria-describedby]="confirmInvalid() ? 'confirm-error' : null" /><button class="password-toggle" type="button" (click)="showConfirmPassword.update(value => !value)" [attr.aria-label]="showConfirmPassword() ? t('Приховати повторений пароль') : t('Показати повторений пароль')" [attr.aria-pressed]="showConfirmPassword()" aria-controls="register-confirm"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><path d="M2 12s3.5-6 10-6 10 6 10 6-3.5 6-10 6S2 12 2 12Z"/><circle cx="12" cy="12" r="3"/></svg></button></div>@if (confirmInvalid()) { <p class="field__error" id="confirm-error">{{ t('Паролі мають збігатися.') }}</p> }</div>
<button class="button button--primary auth-submit" type="submit" [disabled]="loading()">{{ loading() ? t('Надсилаємо…') : t('Зареєструватися') }} <span aria-hidden="true">↗</span></button>
</form> }
<p class="auth-switch">{{ t('Вже маєте обліковий запис?') }} <a routerLink="/login" [queryParams]="booking ? { returnTo: '/account/book' } : {}">{{ t('Увійти') }}</a></p></div></main></div>` })
export class Register {
  protected readonly t = t;
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly booking = bookingReturn(inject(ActivatedRoute).snapshot.queryParamMap.get('returnTo'));
  readonly showPassword = signal(false); readonly showConfirmPassword = signal(false);
  readonly loading = signal(false); readonly success = signal(false); readonly error = signal('');
  readonly form = this.fb.group({ name: ['', [nameValidator, Validators.maxLength(200)]], phone: ['', [Validators.required, phoneValidator]], password: ['', [Validators.required, passwordValidator]], confirmPassword: ['', Validators.required] }, { validators: passwordsMatch });
  invalid(name: 'name' | 'phone' | 'password') { const field = this.form.controls[name]; return field.touched && field.invalid; }
  confirmInvalid() { const field = this.form.controls.confirmPassword; return field.touched && (field.invalid || this.form.hasError('mismatch')); }
  submit() {
    if (this.loading()) return;
    this.form.markAllAsTouched(); if (this.form.invalid) return;
    const { name, phone, password } = this.form.getRawValue();
    this.loading.set(true); this.error.set('');
    this.auth.register({ name: name.trim(), phone, password }).pipe(
      switchMap(() => this.auth.login({ phone, password }).pipe(catchError(() => of(null)))),
      finalize(() => this.loading.set(false)),
    ).subscribe({
      next: session => { this.form.reset(); if (session) void this.router.navigateByUrl(destination(session, this.booking)); else this.success.set(true); },
      error: (error: unknown) => this.error.set(error instanceof HttpErrorResponse && error.status === 429 ? t('Забагато спроб. Зачекайте та спробуйте ще раз.') : error instanceof HttpErrorResponse && error.status === 400 ? t('Не вдалося зареєструватися. Перевірте введені дані та спробуйте ще раз.') : t('Не вдалося надіслати запит. Перевірте з’єднання та спробуйте ще раз.')),
    });
  }
}
