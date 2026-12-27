import { t } from '../../../core/i18n/locale';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Subject, catchError, combineLatest, of, startWith, switchMap, tap } from 'rxjs';
import { CancelAppointment } from '../cancel-appointment/cancel-appointment';
import { AccountShell } from '../account-shell/account-shell';
import { AppointmentDetails, AppointmentsApi, forecastFinish, formatForecast, price, showActualRepairFinish, showActualRepairStart, statusLabel } from '../appointments-api';
import { calendarDate, kyivNumeric } from '../../../shared/time/kyiv-time';
import { AuthService } from '../../../core/auth';

@Component({ selector: 'app-appointment-detail', imports: [RouterLink, AccountShell, CancelAppointment], templateUrl: './appointment-detail.html', styleUrl: './appointment-detail.scss' })
export class AppointmentDetail {
  protected readonly t = t;
  private readonly api = inject(AppointmentsApi);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  readonly session = inject(AuthService).session;
  private readonly retry = new Subject<void>();
  readonly item = signal<AppointmentDetails | null>(null);
  readonly loading = signal(true);
  readonly ownIds = signal<Set<string>>(new Set());
  readonly message = signal('');
  readonly error = signal<'missing' | 'session' | 'failed' | null>(null);
  readonly showActualRepairStart = showActualRepairStart; readonly showActualRepairFinish = showActualRepairFinish;
  readonly statusLabel = statusLabel; readonly format = (value: string) => kyivNumeric(value, true); readonly price = price;
  readonly kyivDate = kyivNumeric; readonly forecastFinish = forecastFinish; readonly formatForecast = formatForecast; readonly calendarDate = calendarDate;
  constructor() {
    this.api.mine('all').pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: items => this.ownIds.set(new Set(items.map(item => item.id))), error: () => this.ownIds.set(new Set()) });
    combineLatest([this.route.paramMap, this.retry.pipe(startWith(undefined))]).pipe(
      tap(() => { this.item.set(null); this.error.set(null); this.loading.set(true); }),
      switchMap(([params]) => this.api.details(params.get('id') ?? '').pipe(catchError((error: unknown) => {
        this.error.set(error instanceof HttpErrorResponse && error.status === 404 ? 'missing' : error instanceof HttpErrorResponse && error.status === 401 ? 'session' : 'failed');
        return of(null);
      }))), takeUntilDestroyed(this.destroyRef),
    ).subscribe(item => { this.item.set(item); this.loading.set(false); });
  }
  onCancelled() { this.message.set(t('Запис скасовано.')); this.reload(); }
  reload() { this.retry.next(); }
}
