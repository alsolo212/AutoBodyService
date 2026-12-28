import { displayLocale } from '../../../core/i18n/locale';
import { t } from '../../../core/i18n/locale';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, DestroyRef, inject, signal, viewChild, WritableSignal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize, Observable } from 'rxjs';
import { statusLabel } from '../../appointments/appointments-api';
import { AdminAppointmentApi, AdminDashboard, ContactReason, ContactTask, DashboardItem, DashboardItemList, DashboardPage } from '../appointment-details/admin-appointment-api';
import { kyivWithOffset } from '../appointment-details/kyiv-date';
import { ManualContactDialog } from '../manual-contact-dialog/manual-contact-dialog';
import { RepairAttention } from '../repair-attention/repair-attention';
import { RepairCapacityApi, RepairCapacityOverview } from '../repair-capacity-api';
import { DashboardPager } from './dashboard-pager/dashboard-pager';
import { CalendarAppointment, InspectionCalendarApi } from '../inspection-calendar/inspection-calendar-api';
import { kyivTime } from '../../../shared/time/kyiv-time';

interface ListState<T> { items: T[]; offset: number; hasMore: boolean; loading: boolean; error: string; retryOffset: number; }
const pageSize = 3;
const preview = <T>(items: T[]): ListState<T> => ({ items: items.slice(0, pageSize), offset: 0, hasMore: items.length > pageSize, loading: false, error: '', retryOffset: 0 });
const shortDate = () => new Intl.DateTimeFormat(displayLocale(), { timeZone: 'Europe/Kyiv', day: '2-digit', month: '2-digit' });

const reasons: Record<ContactReason, string> = {
  get NewAppointment() { return t('Нова заявка'); }, get ScheduleConflictOrReschedule() { return t('Потребує перенесення'); },
  get Agreement() { return t('Узгодження ремонту'); }, get ReadyForPayment() { return t('Автомобіль готовий до оплати'); },
  get RepairDateConflict() { return t('Конфлікт дати ремонту'); }, get AwaitingAgreement() { return t('Очікує погодження'); },
};

@Component({ selector: 'app-admin-dashboard', imports: [RouterLink, ManualContactDialog, RepairAttention, DashboardPager],
  host: { '(window:focus)': 'refreshDayIfNeeded()' }, templateUrl: './dashboard.html', styleUrl: './dashboard.scss' })
export class Dashboard {
  protected readonly t = t;
  private readonly api = inject(AdminAppointmentApi);
  private readonly capacityApi = inject(RepairCapacityApi);
  private readonly calendarApi = inject(InspectionCalendarApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly contactDialog = viewChild.required(ManualContactDialog);
  readonly data = signal<AdminDashboard | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly notice = signal('');
  readonly capacity = signal<RepairCapacityOverview | null>(null);
  readonly capacityLoading = signal(false);
  readonly capacityError = signal('');
  readonly contacts = signal<ListState<ContactTask>>(preview([]));
  readonly upcoming = signal<ListState<DashboardItem>>(preview([]));
  readonly recent = signal<ListState<DashboardItem>>(preview([]));
  readonly cancellations = signal<ListState<DashboardItem>>(preview([]));
  readonly today = signal('');
  readonly inspections = signal<CalendarAppointment[] | null>(null);
  readonly inspectionsLoading = signal(false);
  readonly inspectionsError = signal('');
  readonly slots = signal<{ startUtc: string; endUtc: string }[] | null>(null);
  readonly slotRanges = computed(() => {
    const slots = [...(this.slots() ?? [])].sort((a, b) => Date.parse(a.startUtc) - Date.parse(b.startUtc));
    const ranges: { start: string; last: string; end: string }[] = [];
    for (const slot of slots) {
      const previous = ranges.at(-1);
      if (previous && Date.parse(previous.end) === Date.parse(slot.startUtc)) {
        previous.last = slot.startUtc;
        previous.end = slot.endUtc;
      } else {
        ranges.push({ start: slot.startUtc, last: slot.startUtc, end: slot.endUtc });
      }
    }
    return ranges;
  });
  readonly slotsLoading = signal(false);
  readonly slotsError = signal('');
  private revision = 0;
  readonly format = kyivWithOffset;
  readonly statusLabel = statusLabel;
  readonly formatTime = kyivTime;
  readonly formatCancellation = (value: string) => `${shortDate().format(new Date(value))} · ${kyivTime(value)}`;
  reason(reason: ContactReason) { return reasons[reason] ?? t('Ручний контакт'); }

  constructor() { this.reload(); this.loadCapacity(); this.loadToday(); }
  private todayKyiv() { return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date()); }
  refreshDayIfNeeded() { if (this.today() !== this.todayKyiv()) this.loadToday(); }
  loadToday() {
    if (this.inspectionsLoading() || this.slotsLoading()) return;
    const date = this.todayKyiv();
    this.today.set(date);
    this.inspections.set(null); this.inspectionsError.set(''); this.inspectionsLoading.set(true);
    this.slots.set(null); this.slotsError.set(''); this.slotsLoading.set(true);
    this.calendarApi.appointments(date).pipe(finalize(() => this.inspectionsLoading.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: items => this.inspections.set(items.filter(item => item.status === 'AwaitingInspection' && !item.inspectionPerformed)),
      error: () => this.inspectionsError.set(t('Не вдалося завантажити огляди на сьогодні.')),
    });
    this.calendarApi.available(date).pipe(finalize(() => this.slotsLoading.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => this.slots.set(result.slots),
      error: () => this.slotsError.set(t('Не вдалося завантажити вільний час.')),
    });
  }
  loadCapacity() {
    if (this.capacityLoading()) return;
    this.capacityLoading.set(true); this.capacityError.set('');
    const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
    this.capacityApi.overview(today).pipe(finalize(() => this.capacityLoading.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => this.capacity.set(result),
      error: () => { this.capacity.set(null); this.capacityError.set(t('Не вдалося завантажити.')); },
    });
  }
  reload() {
    if (this.loading()) return;
    this.revision++;
    this.loading.set(true); this.error.set('');
    this.api.dashboard().pipe(finalize(() => this.loading.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: data => {
        this.data.set(data);
        this.contacts.set(preview(data.contactTasks)); this.upcoming.set(preview(data.upcomingInspections));
        this.recent.set(preview(data.newAppointments)); this.cancellations.set(preview(data.cancellations));
      },
      error: (error: unknown) => {
        this.data.set(null);
        this.error.set(error instanceof HttpErrorResponse && error.status === 401 ? t('Сесію завершено. Увійдіть знову.') :
          error instanceof HttpErrorResponse && error.status === 403 ? t('Доступ до панелі заборонено.') : t('Не вдалося завантажити огляд. Спробуйте ще раз.'));
      },
    });
  }
  loadContacts(offset: number) { this.loadPage(this.contacts, offset, this.api.contactTasks(offset, pageSize)); }
  loadItems(list: DashboardItemList, offset: number) {
    const state = list === 'upcoming' ? this.upcoming : list === 'new' ? this.recent : this.cancellations;
    this.loadPage(state, offset, this.api.dashboardItems(list, offset, pageSize));
  }
  private loadPage<T>(state: WritableSignal<ListState<T>>, offset: number, request: Observable<DashboardPage<T>>) {
    if (state().loading || this.loading()) return;
    const revision = this.revision;
    state.update(current => ({ ...current, loading: true, error: '', retryOffset: offset }));
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: page => { if (revision === this.revision) state.set({ items: page.items, offset: page.offset, hasMore: page.hasMore, loading: false, error: '', retryOffset: page.offset }); },
      error: () => { if (revision === this.revision) state.update(current => ({ ...current, loading: false, error: t('Не вдалося завантажити список.') })); },
    });
  }
  markContact(task: ContactTask) {
    if (this.loading()) return;
    this.notice.set('');
    this.contactDialog().open(task.appointmentId, task.reason, { expected: task, fromTask: true });
  }
  contactRecorded() { this.notice.set(t('Ручний контакт відмічено.')); this.reload(); }
}
