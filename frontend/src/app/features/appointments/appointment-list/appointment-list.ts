import { displayLocale } from '../../../core/i18n/locale';
import { t } from '../../../core/i18n/locale';
import { Component, DestroyRef, ElementRef, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subject, catchError, of, startWith, switchMap, tap } from 'rxjs';
import { ApiStatus } from '../../../core/api-status/api-status';
import { CancelAppointment } from '../cancel-appointment/cancel-appointment';
import { AccountShell } from '../account-shell/account-shell';
import { AppointmentCategory, AppointmentSummary, AppointmentsApi, kyivTime, price, repairPeriod, statusLabel } from '../appointments-api';
import { PublicContacts } from '../../../shared/public-contacts/public-contacts';
const numericDate = () => new Intl.DateTimeFormat(displayLocale(), { timeZone: 'Europe/Kyiv', day: '2-digit', month: '2-digit', year: 'numeric' });

@Component({ selector: 'app-appointment-list', imports: [RouterLink, AccountShell, ApiStatus, CancelAppointment, PublicContacts], templateUrl: './appointment-list.html', styleUrl: './appointment-list.scss' })
export class AppointmentList {
  protected readonly t = t;
  private readonly api = inject(AppointmentsApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly requests = new Subject<AppointmentCategory>();
  readonly category = signal<AppointmentCategory>('active');
  readonly items = signal<AppointmentSummary[]>([]);
  readonly loading = signal(true);
  readonly error = signal(false);
  readonly message = signal('');
  readonly contactOpen = signal(false);
  private readonly contactDialog = viewChild.required<ElementRef<HTMLDialogElement>>('contactDialog');
  private contactOpener: HTMLElement | null = null;
  readonly repairPeriod = repairPeriod;
  readonly statusLabel = statusLabel; readonly price = price; readonly kyivTime = kyivTime;
  date(value: string, withTime = false): string { return `${numericDate().format(new Date(value))}${withTime ? ` · ${kyivTime(value)}` : ''}`; }
  pauseDate(value: string): string { const [year, month, day] = value.split('-'); return `${day}.${month}.${year}`; }
  readonly filters: { value: AppointmentCategory; label: string }[] = [{ value: 'active', label: t('Активні') }, { value: 'completed', label: t('Завершені') }, { value: 'cancelled', label: t('Скасовані') }, { value: 'all', label: t('Усі') }];
  constructor() {
    this.requests.pipe(startWith(this.category()), tap(() => { this.loading.set(true); this.error.set(false); this.items.set([]); }),
      switchMap(category => this.api.mine(category).pipe(catchError(() => { this.error.set(true); return of(null); }))),
      takeUntilDestroyed(this.destroyRef)).subscribe(items => { if (items) this.items.set(items); this.loading.set(false); });
  }
  onCancelled() { this.message.set(t('Запис скасовано. За потреби ви можете створити новий запис.')); this.select(this.category(), true); }
  openContact(opener: HTMLElement | null) { this.contactOpener = opener; this.contactOpen.set(true); this.contactDialog().nativeElement.showModal(); }
  closeContact() { this.contactDialog().nativeElement.close(); }
  contactClosed() { this.contactOpen.set(false); if (this.contactOpener?.isConnected) this.contactOpener.focus(); this.contactOpener = null; }
  select(category: AppointmentCategory, keepMessage = false) { if (!keepMessage) this.message.set(''); this.category.set(category); this.requests.next(category); }
}
