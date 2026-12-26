import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Component, DestroyRef, effect, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Subscription, finalize } from 'rxjs';
import { AuthService } from '../../../core/auth';
import { RouterLink } from '@angular/router';
import { kyivLocalToUtc, kyivOffsets, kyivWithOffset } from '../appointment-details/kyiv-date';
import { kyivTime } from '../../../shared/time/kyiv-time';
import { ConfirmDialog } from '../../../shared/confirm-dialog/confirm-dialog';

interface AuditEntry { id: string; occurredAtUtc: string; actorId: string; actorName?: string | null; actorRoles?: string[] | null; objectName?: string | null; action: string; objectType: string; objectId: string; details: Record<string, unknown>; }
interface AuditPage { total: number; page: number; pageSize: number; items: AuditEntry[]; }
const actions: Record<string, string> = {
  AppointmentStatusChanged: 'Зміна статусу замовлення', AppointmentRegistrationNumberChanged: 'Зміна номера автомобіля', AppointmentDetailsChanged: 'Зміна даних замовлення', RepairPlanChanged: 'Зміна плану ремонту', InspectionPerformed: 'Огляд проведено', InspectionRescheduled: 'Перенесення огляду',
  InspectionScheduleChanged: 'Зміна тижневого розкладу', InspectionExceptionChanged: 'Зміна винятку розкладу',
  AssignmentCreated: 'Призначення працівника', AssignmentReleased: 'Зняття призначення',
  AccountPasswordReset: 'Скидання пароля', AccountAdminChanged: 'Зміна ролі адміністратора', AccountBlockedChanged: 'Зміна блокування',
  ExpenseCreated: 'Додавання витрати', ExpenseCorrected: 'Виправлення витрати',
  PriceItemCreated: 'Додавання послуги', PriceItemChanged: 'Зміна послуги', ManualContactRecorded: 'Ручний контакт',
  WorkshopPhoneChanged: 'Зміна телефону майстерні', WorkshopAddressChanged: 'Зміна адреси майстерні', RepairCapacityChanged: 'Зміна кількості робочих місць', RepairOfferDeclined: 'Відмова від пропозиції почати раніше',
  LandingSectionChanged: 'Зміна головної сторінки',
};
const objects: Record<string, string> = { RepairCapacity: 'Робочі місця', WorkshopContacts: 'Контакти майстерні', Appointment: 'Замовлення', EmployeeAssignment: 'Призначення', ApplicationUser: 'Обліковий запис', MonthlyExpense: 'Витрата', InspectionSchedule: 'Тижневий розклад', InspectionDate: 'Дата огляду', PriceListItem: 'Послуга', LandingSection: 'Головна сторінка' };
const landingSections: Record<string, string> = { Brand: 'Бренд і значок', Hero: 'Перший екран', About: 'Про нас', Contacts: 'Фото контактів', Footer: 'Текст футера' };
const statuses: Record<string, string> = { AwaitingInspection: 'Очікує огляду', Scheduled: 'Заплановано', InProgress: 'У роботі', Paused: 'Призупинено', AwaitingPayment: 'Очікує оплати', Completed: 'Завершено', Cancelled: 'Скасовано' };
const modes: Record<string, string> = { Weekly: 'За тижневим розкладом', Closed: 'Закрито', Replace: 'Окремий розклад', Open: 'Відкрито' };
const contacts: Record<string, string> = { NewAppointment: 'Новий запис', ScheduleConflictOrReschedule: 'Конфлікт розкладу або перенесення', Agreement: 'Узгодження', ReadyForPayment: 'Готовність до оплати і видачі', RepairDateConflict: 'Конфлікт дати ремонту', AwaitingAgreement: 'Очікує погодження' };
const yesNo = (value: unknown) => value === true ? 'так' : value === false ? 'ні' : '—';
const record = (value: unknown): Record<string, unknown> => value && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, unknown> : {};
function dayStart(date: string, next = false): string | null {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) return null;
  const instant = new Date(`${date}T00:00:00.000Z`);
  if (!Number.isFinite(instant.getTime()) || instant.toISOString().slice(0, 10) !== date) return null;
  if (next) instant.setUTCDate(instant.getUTCDate() + 1);
  const local = `${instant.toISOString().slice(0, 10)}T00:00`;
  const offsets = kyivOffsets(local);
  return offsets.length === 1 ? kyivLocalToUtc(local, offsets[0]) : null;
}
function schedule(value: unknown): string {
  if (value === null) return 'немає';
  if (Array.isArray(value)) {
    const days = ['нд', 'пн', 'вт', 'ср', 'чт', 'пт', 'сб'];
    return value.length ? value.map(item => { const i = record(item); return `${days[Number(i['DayOfWeek'])] ?? '—'} ${i['Start'] ?? '—'}–${i['End'] ?? '—'}`; }).join('; ') : 'немає інтервалів';
  }
  const d = record(value);
  const intervals = Array.isArray(d['intervals']) ? d['intervals'].map(item => { const i = record(item); return `${i['Start'] ?? '—'}–${i['End'] ?? '—'}`; }).join(', ') : '';
  const slots = Array.isArray(d['slots']) ? d['slots'].map(item => { const i = record(item); return `${i['Start'] ?? '—'}: ${modes[String(i['mode'])] ?? '—'}`; }).join(', ') : '';
  return [modes[String(d['mode'])] ?? '—', intervals, slots].filter(Boolean).join('; ');
}
function expense(value: unknown): string {
  if (value === null) return 'немає';
  const d = record(value);
  const amount = typeof d['amountExact'] === 'string' ? d['amountExact'].replace('.', ',') + ' ₴' : 'див. фінансовий звіт';
  return `${amount}; опис: ${yesNo(d['hasDescription'])}`;
}
export function auditDetails(entry: AuditEntry): string[] {
  const d = entry.details;
  switch (entry.action) {
    case 'AppointmentStatusChanged': return [`${statuses[String(d['from'])] ?? '—'} → ${statuses[String(d['to'])] ?? '—'}`,
      ...(d['to'] === 'Cancelled' ? ['Причина зберігається в історії замовлення.'] : [])];
    case 'RepairPlanChanged': return [`Вартість змінено: ${yesNo(d['priceChanged'])}`, `Терміни змінено: ${yesNo(d['datesChanged'])}`];
    case 'InspectionPerformed': return [`Дата огляду: ${typeof d['date'] === 'string' ? d['date'] : '—'}`];
    case 'InspectionRescheduled': return [`Час огляду: ${typeof d['previous'] === 'string' ? kyivWithOffset(d['previous']) : '—'} → ${typeof d['next'] === 'string' ? kyivWithOffset(d['next']) : '—'}`];
    case 'AccountAdminChanged': return [`Роль адміністратора: ${d['value'] === true ? 'надано' : d['value'] === false ? 'відкликано' : '—'}`];
    case 'AccountBlockedChanged': return [`Обліковий запис: ${d['value'] === true ? 'заблоковано' : d['value'] === false ? 'розблоковано' : '—'}`];
    case 'AssignmentCreated': case 'AssignmentReleased': return entry.action === 'AssignmentReleased' ? [`Автоматично: ${yesNo(d['automatic'])}`] : ['Працівника призначено до ремонту.'];
    case 'ExpenseCreated': case 'ExpenseCorrected': return [`Було: ${expense(d['before'])}`, `Стало: ${expense(d['after'])}`, `Опис змінено: ${yesNo(d['descriptionChanged'])}`];
    case 'InspectionScheduleChanged': case 'InspectionExceptionChanged': return [`Було: ${schedule(d['before'])}`, `Стало: ${schedule(d['after'])}`];
    case 'ManualContactRecorded': return [`Привід: ${contacts[String(d['reason'])] ?? '—'}`];
    case 'AccountPasswordReset': return ['Пароль не зберігається в журналі.'];
    default: return ['Додаткових відомостей немає.'];
  }
}

@Component({
  selector: 'app-audit-log', imports: [ReactiveFormsModule, RouterLink, ConfirmDialog], templateUrl: './audit-log.html', styleUrl: './audit-log.scss',
})
export class AuditLog {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly destroy = inject(DestroyRef);
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly actorDialog = viewChild<ConfirmDialog>('actorDialog');
  private request?: Subscription;
  private key = this.sessionKey();
  private page = 1;
  private applied = { fromDate: '', toDate: '', action: '', actorName: '', actorId: '', direction: 'desc' };
  readonly form = this.fb.group({ fromDate: [''], toDate: [''], action: [''], actorName: ['', Validators.maxLength(200)], direction: ['desc'] });
  readonly choices = Object.entries(actions).map(([value, label]) => ({ value, label }));
  readonly result = signal<AuditPage | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly validation = signal('');
  readonly activeFilters = signal<string[]>([]);
  readonly filtersExpanded = signal(false);
  readonly pendingActor = signal<{ id: string; name: string } | null>(null);
  readonly details = auditDetails;
  readonly actionLabel = (action: string) => actions[action] ?? action;
  readonly objectLabel = (object: string) => objects[object] ?? 'Об’єкт';
  readonly landingSectionLabel = (id: string) => landingSections[id] ?? 'Розділ сторінки';
  readonly namedObject = (object: string) => ['Appointment', 'EmployeeAssignment', 'ApplicationUser', 'PriceListItem'].includes(object);
  readonly roles = (entry: AuditEntry) => entry.actorRoles == null ? 'Роль невідома' :
    ['SuperAdmin', 'Admin', 'User'].find(role => entry.actorRoles!.includes(role)) ?? (entry.actorRoles.length ? entry.actorRoles.join(', ') : 'Без ролі');
  readonly allRoles = (entry: AuditEntry) => entry.actorRoles == null ? 'Невідомо' : entry.actorRoles.length ? entry.actorRoles.join(', ') : 'Ролей не було';
  readonly time = (value: string) => {
    const formatted = new Intl.DateTimeFormat('uk-UA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' }).format(new Date(value));
    const ambiguity = kyivTime(value, true).match(/ \(UTC[+-]\d\d:\d\d\)$/)?.[0] ?? '';
    return formatted + ambiguity;
  };

  constructor() {
    effect(() => {
      const key = this.sessionKey();
      if (key === this.key) return;
      this.key = key; this.request?.unsubscribe(); this.result.set(null); this.error.set('');
      if (this.allowed()) this.load();
    });
    this.destroy.onDestroy(() => this.request?.unsubscribe());
    if (this.allowed()) this.load();
  }
  private allowed() { const s = this.auth.session(); return !!s && !s.mustChangePassword && s.roles.includes('SuperAdmin'); }
  private sessionKey() { const s = this.auth.session(); return s ? `${s.phone}|${[...s.roles].sort().join(',')}|${s.mustChangePassword}` : ''; }
  apply() {
    this.form.markAllAsTouched(); const raw = this.form.getRawValue();
    if (this.form.invalid || (raw.fromDate && !dayStart(raw.fromDate)) || (raw.toDate && !dayStart(raw.toDate, true)) || (raw.fromDate && raw.toDate && raw.fromDate > raw.toDate)) {
      this.validation.set('Перевірте дати та ім’я виконавця.'); return;
    }
    this.validation.set(''); this.applied = { ...raw, actorName: raw.actorName.trim(), actorId: '' }; this.page = 1; this.updateFilters(); this.load();
  }
  changePage(delta: number) { if (!this.loading()) { this.page += delta; this.load(); } }
  askActor(actorId: string, actorName: string | null | undefined) {
    this.pendingActor.set({ id: actorId, name: actorName || 'Ім’я недоступне' });
    this.actorDialog()?.open();
  }
  confirmActor() {
    const actor = this.pendingActor();
    if (!actor) return;
    this.pendingActor.set(null);
    this.form.controls.actorName.setValue('');
    this.validation.set(''); this.applied = { ...this.applied, actorName: '', actorId: actor.id }; this.page = 1;
    this.updateFilters(actor.name); this.load();
  }
  reset() { this.form.reset({ fromDate: '', toDate: '', action: '', actorName: '', direction: 'desc' }); this.apply(); }
  private updateFilters(exactActor?: string) {
    const a = this.applied;
    this.activeFilters.set([a.fromDate && `З ${a.fromDate}`, a.toDate && `До ${a.toDate}`, a.action && this.actionLabel(a.action),
      a.actorName && `Виконавець: ${a.actorName}`, exactActor && `Події виконавця: ${exactActor}`,
      a.direction === 'asc' && 'Спочатку давні'].filter((v): v is string => !!v));
  }
  load() {
    if (!this.allowed()) return;
    this.request?.unsubscribe(); this.loading.set(true); this.error.set(''); this.result.set(null);
    let params = new HttpParams().set('direction', this.applied.direction).set('page', this.page).set('pageSize', 10);
    if (this.applied.fromDate) params = params.set('fromUtc', dayStart(this.applied.fromDate)!);
    if (this.applied.toDate) params = params.set('toUtc', dayStart(this.applied.toDate, true)!);
    if (this.applied.action) params = params.set('action', this.applied.action);
    if (this.applied.actorId) params = params.set('actorId', this.applied.actorId);
    if (this.applied.actorName) params = params.set('actorName', this.applied.actorName);
    const key = this.key, version = this.auth.sessionVersion();
    this.request = this.http.get<AuditPage>('/api/admin/audit-log', { params }).pipe(finalize(() => this.loading.set(false)), takeUntilDestroyed(this.destroy)).subscribe({
      next: page => { if (key === this.sessionKey() && version === this.auth.sessionVersion()) this.result.set(page); },
      error: (err: unknown) => {
        if (key !== this.sessionKey() || version !== this.auth.sessionVersion()) return;
        if (err instanceof HttpErrorResponse && err.status === 401) { this.auth.invalidateSession(); return; }
        if (err instanceof HttpErrorResponse && err.status === 403) {
          this.error.set('Доступ до журналу заборонено.');
          this.auth.getSession().pipe(takeUntilDestroyed(this.destroy)).subscribe({ error: () => {} }); return;
        }
        this.error.set(err instanceof HttpErrorResponse && err.status === 400 ? 'Перевірте параметри журналу.' : 'Не вдалося завантажити журнал.');
      },
    });
  }
}
