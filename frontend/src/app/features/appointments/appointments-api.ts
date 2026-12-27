import { t } from '../../core/i18n/locale';
import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { switchMap } from 'rxjs';
import { formatUah } from '../../shared/money/money';
import { calendarDate, kyivNumeric } from '../../shared/time/kyiv-time';

export type AppointmentStatus = 'AwaitingInspection' | 'Scheduled' | 'InProgress' | 'Paused' | 'AwaitingPayment' | 'Completed' | 'Cancelled';
export type AppointmentCategory = 'all' | 'active' | 'completed' | 'cancelled';
export interface RepairPlan { agreedPriceExact: string; currency: string; plannedStartUtc: string; estimatedFinishUtc: string; calendarDatesOnly?: boolean; forecastFinishUtc?: string | null; forecastCalendarDatesOnly?: boolean; }
export interface AppointmentSummary { actualRepairStartedOn?: string | null; actualRepairFinishedOn?: string | null; repairTerminated?: boolean; id: string; make: string; model: string; maskedVin: string | null; registrationNumber: string | null; inspectionStartUtc: string; status: AppointmentStatus; repairPlan: RepairPlan | null; pauseExpectedReturn: string | null; inspectionPerformed?: boolean; inspectionPerformedOn?: string | null; }
export interface StatusHistory { fromStatus: AppointmentStatus | null; toStatus: AppointmentStatus; changedAtUtc: string; }
export interface Participant { name: string; specialization: string; }
export interface PriceChange { oldPriceExact: string; newPriceExact: string; reason: string; changedAtUtc: string; }
export interface CustomerForecastChange { previousFinishUtc: string; newFinishUtc: string; previousReturn: string | null; newReturn: string | null; changedAtUtc: string; }
export interface CustomerRepairReschedule { previousStartUtc: string; previousFinishUtc: string; previousCalendarDatesOnly: boolean; newStartUtc: string; newFinishUtc: string; newCalendarDatesOnly: boolean; changedAtUtc: string; }
export interface AppointmentDetails { forecastHistory?: CustomerForecastChange[]; repairReschedules?: CustomerRepairReschedule[]; actualRepairStartedOn?: string | null; actualRepairFinishedOn?: string | null; repairTerminated?: boolean; id: string; vin: string | null; registrationNumber: string | null; make: string; model: string; problemDescription: string; inspectionStartUtc: string; status: AppointmentStatus; history: StatusHistory[]; repairPlan: RepairPlan | null; participants: Participant[] | null; priceChanges?: PriceChange[]; inspectionPerformed?: boolean; inspectionPerformedOn?: string | null; pauseExpectedReturn?: string | null; }

/** Facts are shown for repairs that started, including legacy dates that were never recorded. */
type RepairFactsView = Pick<AppointmentDetails, 'status' | 'history' | 'actualRepairStartedOn' | 'actualRepairFinishedOn'>;
export function showActualRepairStart(item: RepairFactsView): boolean {
  if (['InProgress', 'Paused', 'AwaitingPayment', 'Completed'].includes(item.status)) return true;
  if (item.status !== 'Cancelled') return false;
  const lastCancellation = [...item.history].reverse().find(e => e.toStatus === 'Cancelled');
  return !!item.actualRepairStartedOn || !!item.actualRepairFinishedOn ||
    lastCancellation?.fromStatus === 'InProgress' || lastCancellation?.fromStatus === 'Paused';
}
export function showActualRepairFinish(item: RepairFactsView): boolean {
  return item.status === 'AwaitingPayment' || item.status === 'Completed' || item.status === 'Cancelled' && showActualRepairStart(item);
}

/** Repair deadlines are presented as Kyiv calendar dates. */
export function forecastFinish(plan: RepairPlan): string { return plan.forecastFinishUtc ?? plan.estimatedFinishUtc; }
export function formatForecast(plan: RepairPlan): string {
  const value = forecastFinish(plan);
  return kyivNumeric(value);
}

export function repairPeriod(item: { status: AppointmentStatus; repairPlan: RepairPlan | null; actualRepairStartedOn?: string | null; actualRepairFinishedOn?: string | null }): { start: string; finish: string } | null {
  const plan = item.repairPlan;
  if (!plan || item.status === 'Cancelled') return null;
  const actualStart = item.actualRepairStartedOn ? calendarDate(item.actualRepairStartedOn) : t('Дата невідома');
  if (item.status === 'AwaitingPayment' || item.status === 'Completed')
    return { start: actualStart, finish: item.actualRepairFinishedOn ? calendarDate(item.actualRepairFinishedOn) : t('Дата невідома') };
  return { start: item.status === 'InProgress' || item.status === 'Paused' ? actualStart : kyivNumeric(plan.plannedStartUtc), finish: formatForecast(plan) };
}

const labels: Record<AppointmentStatus, string> = { get AwaitingInspection() { return t('Очікує огляду'); }, get Scheduled() { return t('Заплановано'); }, get InProgress() { return t('У роботі'); }, get Paused() { return t('Призупинено'); }, get AwaitingPayment() { return t('Очікує оплати'); }, get Completed() { return t('Завершено'); }, get Cancelled() { return t('Скасовано'); } };
export function statusLabel(status: AppointmentStatus): string { return labels[status] ?? t('Невідомий статус'); }
export { kyivTime } from '../../shared/time/kyiv-time';
export function price(value: string, currency: string): string {
  const amount = formatUah(value);
  return currency === 'UAH' ? amount : amount.replace('₴', currency);
}

@Injectable({ providedIn: 'root' })
export class AppointmentsApi {
  private readonly http = inject(HttpClient);
  mine(category: AppointmentCategory) {
    return this.http.get<AppointmentSummary[]>('/api/appointments/my', category === 'all' ? {} : { params: { category } });
  }
  cancel(id: string) { return this.http.get<void>('/api/auth/antiforgery').pipe(switchMap(() => this.http.post<void>(`/api/appointments/${encodeURIComponent(id)}/cancel`, {}))); }
  details(id: string) { return this.http.get<AppointmentDetails>(`/api/appointments/my/${encodeURIComponent(id)}`); }
}
