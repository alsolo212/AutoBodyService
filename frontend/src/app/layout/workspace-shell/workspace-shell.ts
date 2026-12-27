import { t } from '../../core/i18n/locale';
import { Component, inject, viewChild } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ApiStatus } from '../../core/api-status/api-status';
import { AuthService } from '../../core/auth';
import { Dashboard } from '../../features/admin/dashboard/dashboard';
import { Employees } from '../../features/admin/employees/employees';
import { AssignmentBoard } from '../../features/admin/assignment-board/assignment-board';
import { WorkshopSettings } from '../../features/admin/workshop-settings/workshop-settings';
import { NotificationInbox } from '../../features/notifications/notification-inbox/notification-inbox';
import { Users } from '../../features/admin/users/users';
import { Reports } from '../../features/admin/reports/reports';
import { AdminShell } from '../admin-shell/admin-shell';

@Component({
  selector: 'app-workspace-shell',
  imports: [RouterLink, ApiStatus, Dashboard, Employees, AssignmentBoard, WorkshopSettings, NotificationInbox, Users, Reports, AdminShell],
  template: `
    <app-admin-shell>
      <nav class="breadcrumbs" [attr.aria-label]="t('Шлях сторінки')">@if (section) { <a routerLink="/admin">{{ t('Панель керування') }}</a><span aria-hidden="true">/</span><span aria-current="page">{{ section === 'Звіти' ? t('Контроль та звітність') : t(section) }}</span> } @else { <span aria-current="page">{{ t('Панель керування') }}</span> }</nav>
      @if (!section) { <app-admin-dashboard /> }
      @else if (section === 'Розподіл робіт') { @defer (on immediate) { <app-assignment-board /> } @placeholder { <p role="status">{{ t('Завантажуємо розподіл робіт…') }}</p> } }
      @else if (section === 'Налаштування') { <app-workshop-settings /> }
      @else if (section === 'Сповіщення') { <app-notification-inbox [showEyebrow]="false" /> }
      @else if (section === 'Працівники') { <app-employees /> }
      @else if (section === 'Користувачі') { <app-users /> }
      @else if (section === 'Звіти' && isSuperAdmin()) { @defer (on immediate) { <app-reports /> } @placeholder { <p role="status">{{ t('Завантажуємо звіти…') }}</p> } }
      @else if (section === 'Звіти') { <p role="alert">{{ t('Доступ до звітності обмежено.') }}</p> }
      <app-api-status />
    </app-admin-shell>
  `,
})
export class WorkspaceShell {
  protected readonly t = t;
  private readonly settings = viewChild(WorkshopSettings);
  private readonly auth = inject(AuthService);
  readonly section = inject(ActivatedRoute).snapshot.data['section'] as string | undefined;
  readonly isSuperAdmin = () => this.auth.session()?.roles.includes('SuperAdmin') ?? false;
  canLeave() { return this.settings()?.canLeave() ?? true; }
}
