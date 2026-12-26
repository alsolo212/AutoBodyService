import { BrandName } from '../../shared/brand-name/brand-name';
import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PublicContacts } from '../../shared/public-contacts/public-contacts';
@Component({ selector: 'app-forgot-password', imports: [BrandName, RouterLink, PublicContacts], template: `
<div class="auth-page"><header class="auth-header"><a class="brand" routerLink="/"><app-brand-name [homeLink]="true" /></a><a class="auth-back" routerLink="/">← На головну</a></header><main class="auth-main"><div class="auth-card"><p class="eyebrow"><span class="eyebrow__line"></span> ДОПОМОГА З ДОСТУПОМ</p><h1>Забули пароль?</h1><p class="auth-intro">Зверніться до персоналу сервісу, щоб відновити доступ до облікового запису.</p><div class="auth-note"><strong>Контакти</strong><app-public-contacts /></div><div class="auth-note"><strong>Як це працює</strong><p>Співробітник допоможе підтвердити вашу особу та надасть тимчасовий пароль. Після входу його потрібно буде змінити.</p></div><a class="button button--primary auth-submit" routerLink="/login">Повернутися до входу ↗</a><p class="auth-switch"><a routerLink="/">Повернутися на головну</a></p></div></main></div>` })
export class ForgotPassword {}
