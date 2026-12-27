import { displayLocale } from '../../../core/i18n/locale';
import { t } from '../../../core/i18n/locale';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { finalize, forkJoin } from 'rxjs';
import { AdminShell } from '../../../layout/admin-shell/admin-shell';
import { kyivDate, kyivDateKey, kyivTime } from '../../../shared/time/kyiv-time';
import { CalendarAppointment, InspectionCalendarApi } from './inspection-calendar-api';

const todayKyiv = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());

@Component({
  selector: 'app-inspection-calendar',
  imports: [ReactiveFormsModule, RouterLink, AdminShell],
  templateUrl: './inspection-calendar.html',
  styleUrl: './inspection-calendar.scss',
})
export class InspectionCalendar {
  protected readonly t = t;
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly api = inject(InspectionCalendarApi);
  private readonly destroyRef = inject(DestroyRef);
  readonly dateForm = this.fb.group({ date: [todayKyiv(), Validators.required] });
  readonly loaded = signal(false); readonly loading = signal(false); readonly displayedDate = signal('');
  readonly error = signal('');
  readonly appointments = signal<CalendarAppointment[]>([]);
  readonly slots = signal<{ startUtc: string; endUtc: string }[]>([]);
  readonly formatSelectedDate = (value: string) => new Intl.DateTimeFormat(displayLocale(), { timeZone: 'UTC', day: 'numeric', month: 'long', year: 'numeric' }).format(new Date(`${value}T12:00:00Z`));
  inspectionStatus(item: CalendarAppointment): string {
    if (item.needsReschedule) return t('Потребує перенесення');
    return item.status === 'Cancelled' ? (item.inspectionPerformed ? t('Оглянуто · Скасовано') : t('Скасовано')) : item.inspectionPerformed ? t('Оглянуто') : t('Очікує огляду');
  }
  private requestSerial = 0;
  constructor() { this.load(); }
  load() {
    if (this.dateForm.invalid) return;
    const date = this.dateForm.controls.date.value;
    const serial = ++this.requestSerial;
    this.loaded.set(false); this.loading.set(true); this.error.set('');
    forkJoin({ slots: this.api.available(date), appointments: this.api.appointments(date) })
      .pipe(finalize(() => { if (serial === this.requestSerial) this.loading.set(false); }), takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: result => {
          if (serial !== this.requestSerial) return;
          if (this.dateForm.controls.date.value !== date) { this.error.set(t('Обрану дату змінено. Завантажте її.')); return; }
          this.displayedDate.set(date); this.appointments.set(result.appointments); this.slots.set(result.slots.slots); this.loaded.set(true);
        },
        error: () => { if (serial === this.requestSerial) this.error.set(t('Не вдалося завантажити календар. Перевірте з’єднання та спробуйте ще раз.')); },
      });
  }
  formatTimeEnd(value: string) { return this.formatTime(new Date(new Date(value).getTime() + 30 * 60_000).toISOString()); }
  formatTime(value: string) { return kyivTime(value); }
  bookingDate(value: string) { return kyivDate(value); }
  bookingDateDiffers(item: CalendarAppointment) { return kyivDateKey(item.inspectionStartUtc) !== this.displayedDate(); }
}
