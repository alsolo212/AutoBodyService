import { t } from '../../core/i18n/locale';
import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { finalize } from 'rxjs';
import { AuthService, bookingReturn, destination } from '../../core/auth';
import { PasswordForm } from '../profile/password-form';
import { LogoutControl } from '../../shared/logout-control/logout-control';

@Component({ selector: 'app-change-password-required', imports: [PasswordForm, LogoutControl], template: `
<div class="auth-page"><main class="auth-main"><div class="auth-card"><p class="eyebrow"><span class="eyebrow__line"></span> {{ t('БЕЗПЕКА ОБЛІКОВОГО ЗАПИСУ') }}</p><h1>{{ t('Потрібно змінити пароль.') }}</h1><p class="auth-intro">{{ t('Ви увійшли з тимчасовим паролем. Для продовження встановіть новий пароль.') }}</p>
@if (!changed()) { <app-password-form [forced]="true" (changed)="passwordChanged()" /> }
@else { <p class="profile-success" role="status">{{ t('Пароль змінено. Перевіряємо сесію…') }}</p>@if (sessionError()) { <div class="auth-alert" role="alert">{{ sessionError() }}</div><button class="button button--secondary" type="button" [disabled]="checking()" (click)="checkSession()">{{ t('Перевірити сесію ще раз') }}</button> } }
<app-logout-control /></div></main></div>` })
export class ChangePasswordRequired {
  protected readonly t = t;
  private readonly auth = inject(AuthService); private readonly router = inject(Router);
  private readonly booking = bookingReturn(inject(ActivatedRoute).snapshot.queryParamMap.get('returnTo'));
  readonly changed = signal(false); readonly checking = signal(false); readonly sessionError = signal('');
  passwordChanged() { this.changed.set(true); this.checkSession(); }
  checkSession() {
    if (this.checking()) return;
    this.checking.set(true); this.sessionError.set('');
    this.auth.getSession().pipe(finalize(() => this.checking.set(false))).subscribe({
      next: session => { if (!session) { void this.router.navigate(['/login'], { queryParams: this.booking ? { returnTo: '/account/book' } : {} }); return; } if (session.mustChangePassword) { this.sessionError.set(t('Не вдалося підтвердити зміну пароля. Спробуйте перевірити сесію ще раз.')); return; } void this.router.navigateByUrl(destination(session, this.booking)); },
      error: () => this.sessionError.set(t('Пароль змінено, але не вдалося перевірити сесію. Перевірте з’єднання та повторіть спробу.')),
    });
  }
}
