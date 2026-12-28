import { t } from '../../core/i18n/locale';
import { BrandName } from '../../shared/brand-name/brand-name';
import { NgTemplateOutlet } from '@angular/common';
import { Component, inject, input } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { AuthService } from '../../core/auth';
import { AdminNavigationCounts } from '../../core/admin-navigation-counts';
import { LogoutControl } from '../../shared/logout-control/logout-control';
import { MobileNavigation } from '../../shared/mobile-navigation/mobile-navigation';
import { NotificationBell } from '../../shared/notification-bell/notification-bell';
import { SkipLink } from '../../shared/skip-link/skip-link';

@Component({ selector: 'app-admin-shell', providers: [AdminNavigationCounts], imports: [BrandName, NgTemplateOutlet, RouterLink, RouterLinkActive, LogoutControl, MobileNavigation, NotificationBell, SkipLink], templateUrl: './admin-shell.html', styleUrl: './admin-shell.scss' })
export class AdminShell {
  protected readonly t = t;
  private readonly auth = inject(AuthService);
  readonly navigationCounts = inject(AdminNavigationCounts);
  readonly wide = input(false);
  readonly isSuperAdmin = () => this.auth.session()?.roles.includes('SuperAdmin') ?? false;
}
