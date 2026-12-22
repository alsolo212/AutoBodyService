import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { switchMap } from 'rxjs';

export interface PlanningOrder { id: string; customerName: string; customerPhone: string; make: string; model: string; start: string; finish: string; alternativeStart: string | null; alternativeFinish: string | null; version: number; }
export interface PlanningOverview { conflicts: PlanningOrder[]; earlyOpportunity: PlanningOrder | null; earlyOpportunities: PlanningOrder[]; pauseOffers: PauseOffer[]; overdue: PlanningOrder[]; pauseBufferDays: number; }
export interface ReschedulePreview { appointmentId: string; version: number; agreedStart: string; agreedFinish: string; durationDays: number; alternativeStart: string | null; selectedStart: string | null; selectedFinish: string | null; fits: boolean; }
export interface PauseOffer { pauseId: string; expectedReturn: string; candidate: PlanningOrder | null; bufferDays: number; }
export interface DelayPreview { appointmentId: string; finish: string; confirmationToken: string; conflicts: PlanningOrder[]; }

@Injectable({ providedIn: 'root' })
export class RepairPlanningApi {
  private readonly http = inject(HttpClient);
  overview() { return this.http.get<PlanningOverview>('/api/admin/repair-planning'); }
  reschedulePreview(id: string, start?: string) { return this.http.get<ReschedulePreview>(`/api/admin/repair-planning/${encodeURIComponent(id)}/reschedule-preview`, start ? { params: { start } } : {}); }
  reschedule(id: string, version: number, start: string) { return this.token().pipe(switchMap(() => this.http.post<void>(`/api/admin/repair-planning/${encodeURIComponent(id)}/reschedule`, { version, start, customerAgreed: true }))); }
  pauseOffer(id: string) { return this.http.get<PauseOffer>(`/api/admin/repair-planning/pause/${encodeURIComponent(id)}/offer`); }
  setPauseBuffer(days: number) { return this.token().pipe(switchMap(() => this.http.put<void>('/api/admin/repair-planning/pause-buffer', { days }))); }
  decline(id: string, candidateId: string) { return this.token().pipe(switchMap(() => this.http.post<void>(`/api/admin/repair-planning/pause/${encodeURIComponent(id)}/decline`, { candidateId }))); }
  dismiss(candidate: PlanningOrder, pause: PauseOffer | null) { return this.token().pipe(switchMap(() => this.http.post<void>(`/api/admin/repair-planning/${encodeURIComponent(candidate.id)}/dismiss`, { version: candidate.version, pauseId: pause?.pauseId ?? null, start: candidate.alternativeStart, pauseBufferDays: pause?.bufferDays ?? null, pauseReturn: pause?.expectedReturn ?? null }))); }
  accept(candidate: PlanningOrder, pauseId: string | null, pauseBufferDays: number | null, pauseReturn: string | null) { return this.token().pipe(switchMap(() => this.http.post<void>(`/api/admin/repair-planning/${encodeURIComponent(candidate.id)}/accept-earlier`, { version: candidate.version, pauseId, start: candidate.alternativeStart, pauseBufferDays, pauseReturn, customerAgreed: true }))); }
  delayPreview(id: string, finish: string) { return this.http.get<DelayPreview>(`/api/admin/repair-planning/${encodeURIComponent(id)}/delay-preview`, { params: { finish } }); }
  delay(id: string, version: number, preview: DelayPreview) { return this.token().pipe(switchMap(() => this.http.post<void>(`/api/admin/repair-planning/${encodeURIComponent(id)}/delay`, { version, finish: preview.finish, confirmationToken: preview.confirmationToken, confirmed: true }))); }
  private token() { return this.http.get<void>('/api/auth/antiforgery'); }
}
