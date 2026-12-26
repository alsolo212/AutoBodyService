import { Routes } from '@angular/router';
import { PublicShell } from './layout/public-shell/public-shell';
import { authGuard, guestGuard, temporaryPasswordGuard } from './core/auth-guards';
import type { WorkspaceShell } from './layout/workspace-shell/workspace-shell';
export const routes: Routes = [
  { path: '', component: PublicShell },
  { path: 'login', loadComponent: () => import('./features/auth/login').then(m => m.Login), canActivate: [guestGuard], title: 'Вхід' },
  { path: 'register', loadComponent: () => import('./features/auth/register').then(m => m.Register), canActivate: [guestGuard], title: 'Реєстрація' },
  { path: 'forgot-password', loadComponent: () => import('./features/auth/forgot-password').then(m => m.ForgotPassword), title: 'Відновлення доступу' },
  { path: 'account/change-temporary-password', loadComponent: () => import('./features/auth/change-password-required').then(m => m.ChangePasswordRequired), canActivate: [temporaryPasswordGuard], title: 'Зміна пароля' },
  { path: 'account/notifications', loadComponent: () => import('./features/notifications/notification-page/notification-page').then(m => m.NotificationPage), canActivate: [authGuard], data: { area: 'account' }, title: 'Сповіщення' },
  { path: 'admin/notifications', loadComponent: () => import('./layout/workspace-shell/workspace-shell').then(m => m.WorkspaceShell), canActivate: [authGuard], data: { area: 'admin', section: 'Сповіщення' }, title: 'Сповіщення' },
  { path: 'account/profile', loadComponent: () => import('./features/profile/profile').then(m => m.Profile), canActivate: [authGuard], data: { area: 'account' }, title: 'Мій профіль' },
  { path: 'admin/profile', loadComponent: () => import('./features/profile/profile').then(m => m.Profile), canActivate: [authGuard], data: { area: 'admin' }, title: 'Мій профіль' },
  { path: 'account/book/success', loadComponent: () => import('./features/booking/booking-success/booking-success').then(m => m.BookingSuccess), canActivate: [authGuard], data: { area: 'account' }, title: 'Запис підтверджено' },
  { path: 'account/book', loadComponent: () => import('./features/booking/booking/booking').then(m => m.Booking), canActivate: [authGuard], data: { area: 'account' }, title: 'Запис на огляд' },
  { path: 'account/appointments', loadComponent: () => import('./features/appointments/appointment-list/appointment-list').then(m => m.AppointmentList), canActivate: [authGuard], data: { area: 'account' }, title: 'Мої записи' },
  { path: 'account/appointments/:id', loadComponent: () => import('./features/appointments/appointment-detail/appointment-detail').then(m => m.AppointmentDetail), canActivate: [authGuard], data: { area: 'account' }, title: 'Деталі запису' },
  { path: 'admin/appointments/new', loadComponent: () => import('./features/booking/booking/booking').then(m => m.Booking), canActivate: [authGuard], data: { area: 'admin', guestBooking: true }, title: 'Запис для клієнта' },
  { path: 'admin/appointments/:id', loadComponent: () => import('./features/admin/appointment-details/appointment-details').then(m => m.AppointmentDetailsAdmin), canActivate: [authGuard], data: { area: 'admin' }, title: 'Замовлення' },
  { path: 'admin/appointments', loadComponent: () => import('./features/admin/appointments-board/appointments-board').then(m => m.AppointmentsBoard), canActivate: [authGuard], data: { area: 'admin' }, title: 'Замовлення' },
  { path: 'admin/inspection-calendar', loadComponent: () => import('./features/admin/inspection-calendar/inspection-calendar').then(m => m.InspectionCalendar), canActivate: [authGuard], data: { area: 'admin' }, title: 'Календар оглядів' },
  { path: 'admin/assignments', loadComponent: () => import('./layout/workspace-shell/workspace-shell').then(m => m.WorkspaceShell), canActivate: [authGuard], data: { area: 'admin', section: 'Розподіл робіт' }, title: 'Розподіл робіт' },
  { path: 'admin/employees', loadComponent: () => import('./layout/workspace-shell/workspace-shell').then(m => m.WorkspaceShell), canActivate: [authGuard], data: { area: 'admin', section: 'Працівники' }, title: 'Працівники' },
  { path: 'admin/users', loadComponent: () => import('./layout/workspace-shell/workspace-shell').then(m => m.WorkspaceShell), canActivate: [authGuard], data: { area: 'admin', section: 'Користувачі' }, title: 'Користувачі' },
  { path: 'admin/reports', loadComponent: () => import('./layout/workspace-shell/workspace-shell').then(m => m.WorkspaceShell), canActivate: [authGuard], data: { area: 'admin', role: 'SuperAdmin', section: 'Звіти' }, title: 'Контроль та звітність' },
  { path: 'admin/prices', loadComponent: () => import('./layout/workspace-shell/workspace-shell').then(m => m.WorkspaceShell), canActivate: [authGuard], canDeactivate: [(component: WorkspaceShell) => component.canLeave()], data: { area: 'admin', section: 'Налаштування' }, title: 'Налаштування' },
  { path: 'admin', loadComponent: () => import('./layout/workspace-shell/workspace-shell').then(m => m.WorkspaceShell), canActivate: [authGuard], data: { area: 'admin' }, title: 'Робочий простір' },
];
