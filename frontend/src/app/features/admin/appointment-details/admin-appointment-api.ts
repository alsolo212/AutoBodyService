import { HttpClient, HttpErrorResponse, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { map, switchMap } from 'rxjs';
import { AppointmentDetails, AppointmentStatus, RepairPlan, StatusHistory } from '../../appointments/appointments-api';

export type ContactReason = 'NewAppointment' | 'ScheduleConflictOrReschedule' | 'Agreement' | 'ReadyForPayment' | 'RepairDateConflict' | 'AwaitingAgreement';
export interface AdminStatusHistory extends StatusHistory { actorName: string; reason: string | null; isCorrection?: boolean; previousInspectionStartUtc?: string | null; newInspectionStartUtc?: string | null; }
export interface ManualContact { reason: ContactReason; actorName: string; recordedAtUtc: string; }
export interface PaymentConfirmation { actorName: string; paidAtUtc: string; handedOverAtUtc: string; }
export interface AdminAppointment extends Omit<AppointmentDetails, 'history' | 'registrationNumber'> {
  registrationNumber?: string | null;
  isGuest?: boolean;
  inspectionRecordedAtUtc?: string | null; inspectionRecordedByName?: string | null;
  needsReschedule?: boolean; inspectionReschedules?: { previousStartUtc: string; newStartUtc: string; actorName: string; changedAtUtc: string }[];
  customerName: string; customerPhone: string; version: number; history: AdminStatusHistory[];
  paymentConfirmation: PaymentConfirmation | null; manualContacts: ManualContact[];
  paymentHistory?: PaymentConfirmation[];
  assignments: { id: string; employeeId: string; name: string; specialization: string; assignedById: string; assignedByName: string; assignedAtUtc: string; releasedAtUtc: string | null; releasedById: string | null; releasedByName: string | null }[] | null;
  activePause?: { id: string; reason: string; durationDays: number; workplaceReleased: boolean; startedOn: string; expectedReturn: string; remainingWorkDays?: number | null; isScheduled?: boolean } | null;
  dateConflict?: boolean; conflictDate?: string | null; alternativeStart?: string | null; isOverdue?: boolean; suggestedRemainingWorkDays?: number | null;
  forecastHistory?: { previousFinishUtc: string; newFinishUtc: string; previousReturn: string | null; newReturn: string | null; actorName: string; changedAtUtc: string }[];
  repairReschedules?: { previousStartUtc: string; previousFinishUtc: string; previousCalendarDatesOnly: boolean; newStartUtc: string; newFinishUtc: string; newCalendarDatesOnly: boolean; actorName: string; changedAtUtc: string }[];
  pauseHistory?: { reason: string; durationDays: number; workplaceReleased: boolean; startedOn: string; expectedReturn: string; startedAtUtc: string; endedAtUtc: string | null; startedByName?: string | null; endedByName?: string | null; remainingWorkDays?: number | null }[];
}
export interface RepairPlanChange { version: number; price: string; plannedStartUtc: string; estimatedFinishUtc: string; inspectionPerformed: boolean; customerAgreed?: boolean; priceReason?: string; calendarDatesOnly?: boolean; }
export interface TransitionChange { version: number; target: AppointmentStatus; inspectionPerformed?: boolean; paymentReceived?: boolean; vehicleHandedOver?: boolean; registrationNumber?: string; }
export interface AdminBoardCard { actualRepairStartedOn?: string | null; actualRepairFinishedOn?: string | null; repairTerminated?: boolean; id: string; customerName: string; vin: string | null; registrationNumber?: string | null; make: string; model: string; inspectionStartUtc: string; inspectionStartLocal: string; status: AppointmentStatus; repairPlan: RepairPlan | null; version: number; dateConflict?: boolean; conflictDate?: string | null; inspectionPerformed?: boolean; inspectionPerformedOn?: string | null; needsReschedule?: boolean; pauseExpectedReturn?: string | null; isOverdue?: boolean; isOverCapacity?: boolean; hasActivePause?: boolean; alternativeStart?: string | null; }
export interface AdminBoardPage { items: AdminBoardCard[]; page: number; pageSize: number; total: number; }
export interface AdminBoardFilter { search: string; from: string; to: string; sort: string; direction: string; pageSize: number; onlyUninspected?: boolean; }
export interface DashboardItem { id: string; customerName: string; make: string; model: string; status: AppointmentStatus; inspectionStartUtc: string; inspectionStartLocal: string; occurredAtUtc: string; eventId?: string | null; }
export interface ContactTask { appointmentId: string; customerName: string; make: string; model: string; reason: ContactReason; triggeredAtUtc: string | null; }
export interface AdminDashboard { counts: { awaitingInspection: number; scheduled: number; inProgress: number; awaitingPayment: number }; upcomingInspections: DashboardItem[]; newAppointments: DashboardItem[]; cancellations: DashboardItem[]; contactTasks: ContactTask[]; }
export interface DashboardPage<T> { items: T[]; offset: number; hasMore: boolean; }
export type DashboardItemList = 'upcoming' | 'new' | 'cancellations';

@Injectable({ providedIn: 'root' })
export class AdminAppointmentApi {
  private readonly http = inject(HttpClient);
  dashboard() { return this.http.get<AdminDashboard>('/api/admin/dashboard'); }
  dashboardItems(list: DashboardItemList, offset: number, limit: number) {
    return this.http.get<DashboardPage<DashboardItem>>(`/api/admin/dashboard/items/${list}`, { params: { offset, limit } });
  }
  contactTasks(offset: number, limit: number) {
    return this.http.get<DashboardPage<ContactTask>>('/api/admin/dashboard/contacts', { params: { offset, limit } });
  }
  list(status: AppointmentStatus, page: number, filter: AdminBoardFilter, includePaused = false) {
    let params = new HttpParams().set('status', status).set('page', page).set('pageSize', filter.pageSize).set('sort', filter.sort).set('direction', filter.direction);
    if (filter.search.trim()) params = params.set('search', filter.search.trim());
    if (filter.from) params = params.set('from', filter.from);
    if (filter.to) params = params.set('to', filter.to);
    if (includePaused) params = params.set('includePaused', 'true');
    if (filter.onlyUninspected && status === 'AwaitingInspection') params = params.set('onlyUninspected', 'true');
    return this.http.get<AdminBoardPage>('/api/admin/appointments', { params });
  }
  details(id: string) {
    return this.http.get<AdminAppointment>(`/api/appointments/${encodeURIComponent(id)}`).pipe(map(item => {
      if (!item || typeof item.customerName !== 'string' || typeof item.customerPhone !== 'string' ||
          typeof item.version !== 'number' || !Array.isArray(item.manualContacts))
        throw new HttpErrorResponse({ status: 403, statusText: 'Administrative details unavailable' });
      return item;
    }));
  }
  plan(id: string, body: RepairPlanChange) {
    // The validated decimal literal is sent unchanged, avoiding JavaScript number conversion.
    const { price, ...fields } = body;
    const json = JSON.stringify(fields).slice(0, -1) + ',"price":' + price + '}';
    return this.token().pipe(switchMap(() => this.http.put<void>(`${this.path(id)}/repair-plan`, json, { headers: new HttpHeaders({ 'Content-Type': 'application/json' }) })));
  }
  recordInspection(id: string, version: number) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/inspection-performed`, { version }))); }
  clearInspection(id: string, version: number) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/inspection-performed/clear`, { version }))); }
  rescheduleInspection(id: string, version: number, inspectionStartUtc: string) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/reschedule-inspection`, { version, inspectionStartUtc }))); }
  schedule(id: string, body: { version: number; price: string; start: string; durationDays: number; inspectionPerformed: boolean; inspectionPerformedOn?: string; priceReason?: string; registrationNumber?: string }) {
    const { price, ...fields } = body;
    const json = JSON.stringify(fields).slice(0, -1) + ',"price":' + price + '}';
    return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/schedule`, json, { headers: new HttpHeaders({ 'Content-Type': 'application/json' }) })));
  }
  transition(id: string, body: TransitionChange) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/transition`, body))); }
  setRegistrationNumber(id: string, version: number, registrationNumber: string | null) { return this.token().pipe(switchMap(() => this.http.put<void>(`${this.path(id)}/registration-number`, { version, registrationNumber }))); }
  correctDetails(id: string, body: { version: number; make: string; model: string; vin: string | null; registrationNumber: string | null; problemDescription: string; customerName?: string; customerPhone?: string }) {
    return this.token().pipe(switchMap(() => this.http.put<void>(`${this.path(id)}/details`, body)));
  }
  pause(id: string, body: { version: number; reason: string; start: string; expectedReturn: string; remainingWorkDays: number; workplaceReleased: boolean }) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/pause`, body))); }
  cancelScheduledPause(id: string, version: number) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/pause/scheduled/cancel`, { version }))); }
  releasePauseWorkplace(id: string, version: number) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/pause/release-workplace`, { version }))); }
  changePauseReturn(id: string, version: number, expectedReturn: string) { return this.token().pipe(switchMap(() => this.http.put<void>(`${this.path(id)}/pause/expected-return`, { version, expectedReturn }))); }
  resume(id: string, version: number, forecastFinish?: string) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/resume`, { version, ...(forecastFinish ? { forecastFinish } : {}) }))); }
  terminate(id: string, version: number, price: string, reason: string) {
    const json = JSON.stringify({ version, reason, workplaceReleased: true }).slice(0, -1) + ',"price":' + price + '}';
    return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/terminate`, json, { headers: new HttpHeaders({ 'Content-Type': 'application/json' }) })));
  }
  cancel(id: string, version: number, reason: string, workplaceReleased = false) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/cancel`, { version, confirmed: true, reason, ...(workplaceReleased ? { workplaceReleased: true } : {}) }))); }
  correctStatus(id: string, body: { version: number; target: AppointmentStatus; reason: string; confirmed: boolean; inspectionStartUtc?: string }) {
    return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/correct-status`, body)));
  }
  contact(id: string, reason: ContactReason, snapshot: { version: number; customerPhone: string; customerName: string }) { return this.token().pipe(switchMap(() => this.http.post<void>(`${this.path(id)}/manual-contact`, { reason, ...snapshot }))); }
  private path(id: string) { return `/api/admin/appointments/${encodeURIComponent(id)}`; }
  private token() { return this.http.get<void>('/api/auth/antiforgery'); }
}
