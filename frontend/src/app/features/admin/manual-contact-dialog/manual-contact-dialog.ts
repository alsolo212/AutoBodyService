import { t } from '../../../core/i18n/locale';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, Input, inject, output, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize } from 'rxjs';
import { AdminAppointment, AdminAppointmentApi, ContactReason } from '../appointment-details/admin-appointment-api';
import { calendarDate, kyivDateKey, kyivNumeric } from '../../../shared/time/kyiv-time';
import { RouterLink } from '@angular/router';

const labels: Record<ContactReason, string> = {
  get NewAppointment() { return t('Нова заявка'); }, get ScheduleConflictOrReschedule() { return t('Конфлікт або перенесення огляду'); },
  get Agreement() { return t('Узгодження ремонту'); }, get ReadyForPayment() { return t('Автомобіль готовий до оплати'); },
  get RepairDateConflict() { return t('Конфлікт дати ремонту'); }, get AwaitingAgreement() { return t('Очікує погодження'); },
};
const prompts: Record<ContactReason, string> = {
  get NewAppointment() { return t('щодо запису на огляд'); }, get ScheduleConflictOrReschedule() { return t('щодо зміни часу огляду'); },
  get Agreement() { return t('щодо узгодження ремонту'); }, get ReadyForPayment() { return t('щодо оплати та видачі автомобіля'); },
  get RepairDateConflict() { return t('щодо перенесення запланованого ремонту'); }, get AwaitingAgreement() { return t('щодо погодження ремонту'); },
};

@Component({ selector: 'app-manual-contact-dialog', imports: [RouterLink], templateUrl: './manual-contact-dialog.html', styleUrl: './manual-contact-dialog.scss' })
export class ManualContactDialog {
  protected readonly t = t;
  @Input() dialogId = 'manual-contact';
  private readonly api = inject(AdminAppointmentApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private serial = 0;
  readonly recorded = output<void>();
  readonly repairDateRequested = output<void>();
  readonly loading = signal(false); readonly saving = signal(false);
  readonly item = signal<AdminAppointment | null>(null); readonly error = signal(''); readonly copied = signal('');
  readonly reason = signal<ContactReason>('NewAppointment');
  readonly labels = labels;
  readonly kyivDate = kyivNumeric;
  readonly calendarDate = calendarDate;
  duration(item: AdminAppointment) {
    if (!item.repairPlan) return null;
    const start = kyivDateKey(item.repairPlan.plannedStartUtc), end = kyivDateKey(item.repairPlan.estimatedFinishUtc);
    return Math.round((Date.parse(`${end}T00:00:00Z`) - Date.parse(`${start}T00:00:00Z`)) / 86400000) + 1;
  }
  lastConflictContact(item: AdminAppointment) { return item.manualContacts.find(contact => contact.reason === 'RepairDateConflict'); }
  readonly kyivWithOffset = (value: string) => kyivNumeric(value, true);

  open(id: string, reason: ContactReason, expected?: { customerName: string; make: string; model: string }, checkTaskStatus = false) {
    if (this.saving()) return;
    const serial = ++this.serial;
    this.item.set(null); this.error.set(''); this.copied.set(''); this.reason.set(reason); this.loading.set(true);
    this.dialog().nativeElement.showModal();
    this.api.details(id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: item => {
        if (serial !== this.serial) return;
        this.loading.set(false);
        if (expected && (item.customerName !== expected.customerName || item.make !== expected.make || item.model !== expected.model)) {
          this.error.set(t('Дані клієнта або автомобіля змінилися. Оновіть замовлення перед зв’язком.')); return;
        }
        const expectedStatus: Partial<Record<ContactReason, string>> = { NewAppointment: 'AwaitingInspection', Agreement: 'Scheduled', ReadyForPayment: 'AwaitingPayment' };
        if (checkTaskStatus && expectedStatus[reason] && item.status !== expectedStatus[reason]) {
          this.error.set(t('Стан замовлення змінився. Оновіть список завдань перед зв’язком.')); return;
        }
        if (checkTaskStatus && reason === 'AwaitingAgreement' && (item.status !== 'AwaitingInspection' || !item.inspectionPerformed)) {
          this.error.set(t('Стан замовлення змінився. Оновіть список завдань перед зв’язком.')); return;
        }
        if (reason === 'RepairDateConflict' && (item.status !== 'Scheduled' || !item.dateConflict)) {
          this.error.set(t('Конфлікт дати ремонту вже усунуто. Оновіть список завдань.')); return;
        }
        if (checkTaskStatus && reason === 'ScheduleConflictOrReschedule' && !item.needsReschedule) {
          this.error.set(t('Конфлікт розкладу вже усунуто. Оновіть список завдань.')); return;
        }
        if (!item.customerPhone?.trim() || ['Completed', 'Cancelled'].includes(item.status)) {
          this.error.set(t('Телефон недоступний або замовлення вже завершено. Оновіть дані.')); return;
        }
        this.item.set(item);
      },
      error: (error: unknown) => { if (serial === this.serial) { this.loading.set(false); this.error.set(error instanceof HttpErrorResponse && error.status === 403 ? t('Доступ заборонено або телефон клієнта недоступний. Оновіть дані.') : t('Не вдалося завантажити актуальні дані клієнта.')); } },
    });
  }
  message(item: AdminAppointment) { return t('Вітаємо! Будь ласка, зв’яжіться з автосервісом {0} автомобіля {1} {2}.', prompts[this.reason()], item.make, item.model); }
  chooseRepairDate() { if (this.saving()) return; this.close(); this.repairDateRequested.emit(); }
  close() { if (!this.saving()) this.dialog().nativeElement.close(); }
  closed() { this.serial++; this.item.set(null); }
  cancel(event: Event) { if (this.saving()) event.preventDefault(); }
  async copy(value: string) {
    try { await navigator.clipboard.writeText(value); this.copied.set(t('Скопійовано.')); }
    catch { this.copied.set(t('Не вдалося скопіювати. Виділіть текст і скопіюйте вручну.')); }
  }
  confirm() {
    const item = this.item(); if (!item || this.loading() || this.saving()) return;
    this.saving.set(true); this.error.set('');
    this.api.contact(item.id, this.reason(), { version: item.version, customerPhone: item.customerPhone, customerName: item.customerName })
      .pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
        next: () => { this.saving.set(false); this.close(); this.recorded.emit(); },
        error: (error: unknown) => this.error.set(error instanceof HttpErrorResponse && error.status === 409
          ? t('Дані або стан замовлення змінилися. Закрийте вікно й відкрийте актуальні дані.')
          : t('Не вдалося зберегти відмітку. Перевірте доступ і з’єднання.')),
      });
  }
}
