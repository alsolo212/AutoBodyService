import { t } from '../../../core/i18n/locale';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Observable, finalize, forkJoin } from 'rxjs';
import { kyivTime } from '../../../shared/time/kyiv-time';
import { statusLabel } from '../../appointments/appointments-api';
import { ConfirmDialog } from '../../../shared/confirm-dialog/confirm-dialog';
import { DateChange, DateMode, Day, InspectionCalendarApi, SchedulePreview, SlotMode, WeeklyChange } from '../inspection-calendar/inspection-calendar-api';

const todayKyiv = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
const shortTime = (value: string) => value.slice(0, 5);

@Component({
  selector: 'app-schedule-settings',
  imports: [ReactiveFormsModule, RouterLink, ConfirmDialog],
  templateUrl: './schedule-settings.html',
  styleUrl: './schedule-settings.scss',
})
export class ScheduleSettings {
  protected readonly t = t;
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly api = inject(InspectionCalendarApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly confirmDialog = viewChild.required(ConfirmDialog);
  readonly days: { value: Day; label: string }[] = [
    { value: 'Monday', label: t('Понеділок') }, { value: 'Tuesday', label: t('Вівторок') },
    { value: 'Wednesday', label: t('Середа') }, { value: 'Thursday', label: t('Четвер') },
    { value: 'Friday', label: t('П’ятниця') }, { value: 'Saturday', label: t('Субота') }, { value: 'Sunday', label: t('Неділя') },
  ];
  readonly loaded = signal(false); readonly displayedDate = signal('');
  readonly loading = signal(false); readonly saving = signal(false); readonly error = signal(''); readonly message = signal('');
  readonly preview = signal<SchedulePreview | null>(null);
  readonly dateForm = this.fb.group({ date: [todayKyiv(), Validators.required] });
  readonly weeklyForm = this.fb.group({ intervals: this.fb.array<ReturnType<ScheduleSettings['weeklyRow']>>([]) });
  readonly exceptionForm = this.fb.group({ mode: this.fb.control<DateMode>('Weekly'), reason: ['', Validators.maxLength(500)], intervals: this.fb.array<ReturnType<ScheduleSettings['intervalRow']>>([]), slots: this.fb.array<ReturnType<ScheduleSettings['slotRow']>>([]) });
  readonly weeklyIntervals = this.weeklyForm.controls.intervals;
  readonly dateIntervals = this.exceptionForm.controls.intervals;
  readonly slotRules = this.exceptionForm.controls.slots;
  private version = '';
  private loadedDate = '';
  private requestSerial = 0;
  private pending: { kind: 'weekly'; body: WeeklyChange } | { kind: 'date'; body: DateChange } | null = null;
  readonly statusLabel = statusLabel; readonly formatDate = (value: string) => kyivTime(value, true);

  constructor() {
    const date = inject(ActivatedRoute).snapshot.queryParamMap.get('date');
    if (date && /^\d{4}-\d{2}-\d{2}$/.test(date) && date >= '0002-01-01' && date <= '9998-12-31' && Number.isFinite(Date.parse(date))) this.dateForm.controls.date.setValue(date);
    this.load();
  }
  weeklyRow(dayOfWeek: Day = 'Monday', start = '', end = '') { return this.fb.group({ dayOfWeek: this.fb.control<Day>(dayOfWeek), start: [shortTime(start), Validators.required], end: [shortTime(end), Validators.required] }); }
  intervalRow(start = '', end = '') { return this.fb.group({ start: [shortTime(start), Validators.required], end: [shortTime(end), Validators.required] }); }
  slotRow(start = '', mode: SlotMode = 'Closed') { return this.fb.group({ start: [shortTime(start), Validators.required], mode: this.fb.control<SlotMode>(mode) }); }
  addWeekly(day: Day) { this.weeklyIntervals.push(this.weeklyRow(day, '08:00', '08:30')); this.weeklyForm.markAsDirty(); }
  removeWeekly(index: number) { this.weeklyIntervals.removeAt(index); this.weeklyForm.markAsDirty(); }
  addInterval() { this.dateIntervals.push(this.intervalRow('08:00', '08:30')); this.exceptionForm.markAsDirty(); }
  addSlot() { this.slotRules.push(this.slotRow('08:00')); this.exceptionForm.markAsDirty(); }
  removeInterval(index: number) { this.dateIntervals.removeAt(index); this.exceptionForm.markAsDirty(); }
  removeSlot(index: number) { this.slotRules.removeAt(index); this.exceptionForm.markAsDirty(); }
  hasUnsavedChanges() { return this.weeklyForm.dirty || this.exceptionForm.dirty; }
  load(discardConfirmed = false) {
    if (this.dateForm.invalid || this.saving()) return;
    if (!discardConfirmed && this.hasUnsavedChanges() && !window.confirm(t('Незбережені зміни графіка буде втрачено. Завантажити дані?'))) return;
    const date = this.dateForm.getRawValue().date;
    const serial = ++this.requestSerial;
    this.loaded.set(false); this.version = ''; this.preview.set(null);
    this.loading.set(true); this.error.set(''); this.message.set('');
    forkJoin({ weekly: this.api.weekly(), date: this.api.date(date) }).pipe(finalize(() => { if (serial === this.requestSerial) this.loading.set(false); }), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => {
        if (serial !== this.requestSerial) return;
        if (this.dateForm.getRawValue().date !== date) { this.error.set(t('Обрану дату змінено. Завантажте її.')); return; }
        if (result.weekly.version !== result.date.version) { this.error.set(t('Графік змінився під час завантаження. Оновіть дані.')); return; }
        this.version = result.weekly.version; this.loadedDate = date; this.displayedDate.set(date); this.loaded.set(true);
        this.weeklyIntervals.clear(); result.weekly.intervals.forEach(i => this.weeklyIntervals.push(this.weeklyRow(i.dayOfWeek, i.start, i.end)));
        const exception = result.date.exception;
        this.dateIntervals.clear(); this.slotRules.clear();
        exception?.intervals.forEach(i => this.dateIntervals.push(this.intervalRow(i.start, i.end)));
        exception?.slots.forEach(s => this.slotRules.push(this.slotRow(s.start, s.mode)));
        this.exceptionForm.patchValue({ mode: exception?.mode ?? 'Weekly', reason: exception?.reason ?? '' });
        this.weeklyForm.markAsPristine(); this.exceptionForm.markAsPristine();
      },
      error: () => { if (serial === this.requestSerial) this.error.set(t('Не вдалося завантажити календар. Перевірте з’єднання та спробуйте ще раз.')); },
    });
  }
  requestSave(kind: 'weekly' | 'date' | 'reset') {
    if (this.loading() || this.saving() || !this.version) return;
    this.error.set(''); this.preview.set(null);
    if (this.dateForm.getRawValue().date !== this.loadedDate) { this.error.set(t('Спочатку завантажте обрану дату.')); return; }
    if (kind === 'weekly' && this.weeklyForm.invalid || kind === 'date' && (this.exceptionForm.controls.reason.invalid || (this.exceptionForm.controls.mode.value === 'Replace' && this.dateIntervals.invalid) || (this.exceptionForm.controls.mode.value !== 'Closed' && this.slotRules.invalid))) { this.error.set(t('Заповніть усі поля інтервалів.')); return; }
    if (kind === 'date' && this.exceptionForm.controls.mode.value === 'Replace' && this.dateIntervals.length === 0) { this.error.set(t('Додайте хоча б один інтервал для цієї дати.')); return; }
    if ((kind === 'weekly' ? this.exceptionForm.dirty : this.weeklyForm.dirty) &&
        !window.confirm(t('Після збереження інші незбережені зміни графіка буде втрачено. Продовжити?'))) return;
    const date = this.dateForm.getRawValue().date; const value = this.exceptionForm.getRawValue();
    const exception = kind === 'reset' ? null : { mode: value.mode, reason: value.reason.trim() || null, intervals: value.mode === 'Replace' ? value.intervals : [], slots: value.mode === 'Closed' ? [] : value.slots };
    const pending = kind === 'weekly' ? { kind: 'weekly' as const, body: { version: this.version, intervals: this.weeklyForm.getRawValue().intervals } } : { kind: 'date' as const, body: { version: this.version, date, exception } };
    const before = JSON.stringify([this.dateForm.getRawValue(), this.weeklyForm.getRawValue(), this.exceptionForm.getRawValue()]);
    this.saving.set(true);
    const operation = pending.kind === 'weekly' ? this.api.previewWeekly(pending.body) : this.api.previewDate(pending.body);
    operation.pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({ next: result => {
      if (before !== JSON.stringify([this.dateForm.getRawValue(), this.weeklyForm.getRawValue(), this.exceptionForm.getRawValue()])) { this.error.set(t('Дані змінилися. Повторіть перевірку.')); return; }
      this.pending = pending; this.preview.set(result); this.confirmDialog().open();
    }, error: (error: unknown) => this.showSaveError(error) });
  }
  save() {
    const pending = this.pending; const preview = this.preview();
    if (this.saving() || this.loading() || !pending || !preview) return;
    this.pending = null; this.saving.set(true); this.error.set('');
    const operation: Observable<unknown> = pending.kind === 'weekly' ? this.api.saveWeekly({ ...pending.body, confirmationToken: preview.confirmationToken }) : this.api.saveDate({ ...pending.body, confirmationToken: preview.confirmationToken });
    operation.pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.weeklyForm.markAsPristine(); this.exceptionForm.markAsPristine(); this.saving.set(false); this.load(true); this.message.set(t('Зміни збережено. Наявні записи збережено.')); },
      error: (error: unknown) => this.showSaveError(error),
    });
  }
  private showSaveError(error: unknown) { this.error.set(error instanceof HttpErrorResponse && error.status === 409 ? t('Графік або записи змінилися. Оновіть дані та повторіть перевірку.') : error instanceof HttpErrorResponse && error.status === 400 ? t('Некоректні або перехресні інтервали. Перевірте час і тривалість.') : t('Не вдалося перевірити або зберегти графік. Спробуйте ще раз.')); }
  formatTimeEnd(value: string) { return this.formatTime(new Date(new Date(value).getTime() + 30 * 60_000).toISOString()); }
  formatTime(value: string) { return kyivTime(value); }
}
