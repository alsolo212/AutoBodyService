import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, HostListener, computed, effect, inject, input, output, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize } from 'rxjs';
import { ConfirmDialog } from '../../../shared/confirm-dialog/confirm-dialog';
import { AppointmentStatus, AppointmentsApi } from '../appointments-api';
import { kyivTime } from '../../../shared/time/kyiv-time';

@Component({ selector: 'app-cancel-appointment', imports: [ConfirmDialog, RouterLink], templateUrl: './cancel-appointment.html', styleUrl: './cancel-appointment.scss' })
export class CancelAppointment {
  readonly id = input.required<string>();
  readonly status = input.required<AppointmentStatus>();
  readonly inspectionStartUtc = input.required<string>();
  readonly inspectionPerformed = input(false);
  readonly isOwn = input.required<boolean>();
  readonly vehicle = input('');
  readonly showView = input(false);
  readonly cancelled = output<void>();
  readonly contactRequested = output<HTMLElement | null>();
  readonly saving = signal(false);
  readonly error = signal('');
  private readonly api = inject(AppointmentsApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly element = inject(ElementRef<HTMLElement>);
  private readonly dialog = viewChild.required(ConfirmDialog);
  private readonly now = signal(Date.now());
  readonly available = computed(() => this.isOwn() && !this.inspectionPerformed() && this.status() === 'AwaitingInspection' && Date.parse(this.inspectionStartUtc()) > this.now());
  readonly description = computed(() => {
    const vehicle = this.vehicle() ? ` для ${this.vehicle()}` : '';
    const date = Number.isFinite(Date.parse(this.inspectionStartUtc())) ? ` на ${kyivTime(this.inspectionStartUtc(), true)} за Києвом` : '';
    return `Запис на огляд${vehicle}${date} буде скасовано. Щоб обрати інший час, потрібно створити новий запис.`;
  });

  constructor() {
    effect(onCleanup => {
      const remaining = Date.parse(this.inspectionStartUtc()) - this.now();
      if (remaining <= 0 || !Number.isFinite(remaining)) return;
      const timer = setTimeout(() => this.now.set(Date.now()), Math.min(remaining + 1, 2_147_483_647));
      onCleanup(() => clearTimeout(timer));
    });
  }
  open() { this.error.set(''); this.dialog().open(); }
  requestContact(menu: HTMLDetailsElement) { menu.open = false; this.contactRequested.emit(menu.querySelector('summary')); }
  @HostListener('document:click', ['$event'])
  closeOnOutsideClick(event: MouseEvent) {
    if (!this.element.nativeElement.contains(event.target as Node)) this.closeMenu();
  }
  @HostListener('document:keydown.escape')
  closeOnEscape() { this.closeMenu(true); }
  private closeMenu(restoreFocus = false) {
    const menu = this.element.nativeElement.querySelector('details.actions');
    if (menu?.open) { menu.open = false; if (restoreFocus) menu.querySelector('summary')?.focus(); }
  }
  confirm() {
    if (this.saving()) return;
    if (!this.isOwn() || this.inspectionPerformed() || this.status() !== 'AwaitingInspection' || Date.parse(this.inspectionStartUtc()) <= Date.now()) {
      this.now.set(Date.now()); this.error.set('Час огляду вже настав або запис змінився. Оновіть сторінку.'); return;
    }
    this.error.set(''); this.saving.set(true);
    this.api.cancel(this.id()).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => this.cancelled.emit(),
      error: (error: unknown) => this.error.set(error instanceof HttpErrorResponse && error.status === 409
        ? 'Запис уже змінився або час огляду настав. Оновіть сторінку.'
        : error instanceof HttpErrorResponse && error.status === 401
          ? 'Сесію завершено. Увійдіть знову та перевірте стан запису.'
          : error instanceof HttpErrorResponse && (error.status === 403 || error.status === 404)
            ? 'Запис недоступний. Перевірте доступ або зверніться до сервісу.'
            : 'Не вдалося підтвердити скасування. Перевірте стан запису перед повторною спробою. Якщо помилка повторюється, зверніться до сервісу.'),
    });
  }
}
