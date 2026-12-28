import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, Input, computed, inject, output, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize, forkJoin, map, of } from 'rxjs';
import { t, type Language } from '../../../core/i18n/locale';
import { calendarDate, kyivNumeric } from '../../../shared/time/kyiv-time';
import { AdminAppointment, AdminAppointmentApi, ContactReason } from '../appointment-details/admin-appointment-api';
import { PlanningOrder, RepairPlanningApi } from '../repair-planning-api';
import { ContactMessagePreview } from './contact-message-preview';
import { contactMessage, repairDuration } from './contact-message';

export const contactLabels: Record<ContactReason, string> = {
  get NewAppointment() { return t('Нова заявка'); },
  get ScheduleConflictOrReschedule() { return t('Конфлікт або перенесення огляду'); },
  get Agreement() { return t('Узгодження ремонту'); },
  get ReadyForPayment() { return t('Готовність до оплати та видачі'); },
  get RepairDateConflict() { return t('Конфлікт дати ремонту'); },
  get AwaitingAgreement() { return t('Очікує погодження'); },
};

interface ContactOptions {
  expected?: Pick<AdminAppointment, 'customerName' | 'make' | 'model'>;
  fromTask?: boolean;
  language?: Language;
  offer?: { candidate: PlanningOrder; pauseId: string | null };
}

function matchesTask(item: AdminAppointment, reason: ContactReason): boolean {
  switch (reason) {
    case 'NewAppointment': return item.status === 'AwaitingInspection';
    case 'AwaitingAgreement': return item.status === 'AwaitingInspection' && !!item.inspectionPerformed;
    case 'Agreement': return item.status === 'Scheduled' || !!item.isGuest && ['InProgress', 'Paused', 'AwaitingPayment'].includes(item.status);
    case 'ReadyForPayment': return item.status === 'AwaitingPayment';
    case 'RepairDateConflict': return item.status === 'Scheduled' && !!item.dateConflict;
    case 'ScheduleConflictOrReschedule': return item.status === 'AwaitingInspection' && !item.inspectionPerformed && !!item.needsReschedule;
  }
}

@Component({
  selector: 'app-manual-contact-dialog', imports: [RouterLink, ContactMessagePreview],
  templateUrl: './manual-contact-dialog.html', styleUrl: './manual-contact-dialog.scss',
})
export class ManualContactDialog {
  protected readonly t = t;
  @Input() dialogId = 'manual-contact';
  private readonly api = inject(AdminAppointmentApi);
  private readonly planning = inject(RepairPlanningApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');
  private serial = 0;
  readonly recorded = output<void>();
  readonly repairDateRequested = output<void>();
  readonly languageChanged = output<Language>();
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly item = signal<AdminAppointment | null>(null);
  readonly error = signal('');
  readonly copied = signal('');
  readonly reason = signal<ContactReason>('NewAppointment');
  readonly language = signal<Language>('uk');
  private readonly offer = signal<PlanningOrder | null>(null);
  readonly labels = contactLabels;
  readonly kyivDate = kyivNumeric;
  readonly calendarDate = calendarDate;
  readonly duration = repairDuration;
  lastConflictContact(item: AdminAppointment) { return item.manualContacts.find(contact => contact.reason === 'RepairDateConflict'); }
  readonly kyivWithOffset = (value: string) => kyivNumeric(value, true);
  readonly inspectionTime = computed(() => {
    const start = this.item()?.inspectionStartUtc;
    return start && Number.isFinite(Date.parse(start)) ? this.kyivWithOffset(start) : null;
  });
  readonly message = computed(() => {
    const item = this.item();
    return item ? contactMessage(item, this.reason(), this.language(), this.offer()) : '';
  });
  readonly canRecord = computed(() => {
    const item = this.item();
    const reason = this.reason();
    return !!item && (reason !== 'RepairDateConflict' && reason !== 'AwaitingAgreement' || matchesTask(item, reason));
  });
  readonly canReschedule = computed(() => {
    const item = this.item();
    if (item?.status !== 'AwaitingInspection' || item.inspectionPerformed) return false;
    return this.reason() === 'ScheduleConflictOrReschedule'
      || this.reason() === 'NewAppointment' && Date.parse(item.inspectionStartUtc) <= Date.now();
  });

  open(id: string, reason: ContactReason, { expected, fromTask, language, offer }: ContactOptions = {}) {
    if (this.saving()) return;
    const serial = ++this.serial;
    this.item.set(null); this.error.set(''); this.copied.set(''); this.reason.set(reason); this.loading.set(true);
    this.language.set(language ?? 'uk');
    this.offer.set(null);
    this.dialog().nativeElement.showModal();

    const freshOffer = !offer ? of(null) : offer.pauseId
      ? this.planning.pauseOffer(offer.pauseId).pipe(map(result => result.candidate))
      : this.planning.overview().pipe(map(result => (result.earlyOpportunities ?? (result.earlyOpportunity ? [result.earlyOpportunity] : []))
        .find(candidate => candidate.id === id) ?? null));

    forkJoin({ item: this.api.details(id), candidate: freshOffer }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: ({ item, candidate }) => {
        if (serial !== this.serial) return;
        this.loading.set(false);
        if (expected && (item.customerName !== expected.customerName || item.make !== expected.make || item.model !== expected.model)) {
          this.error.set(t('Дані клієнта або автомобіля змінилися. Оновіть замовлення перед зв’язком.')); return;
        }
        if (fromTask && !matchesTask(item, reason)) {
          this.error.set(reason === 'RepairDateConflict' ? t('Конфлікт дати ремонту вже усунуто. Оновіть список завдань.')
            : reason === 'ScheduleConflictOrReschedule' ? t('Конфлікт розкладу вже усунуто. Оновіть список завдань.')
            : t('Стан замовлення змінився. Оновіть список завдань перед зв’язком.'));
          return;
        }
        if (!item.customerPhone?.trim() || ['Completed', 'Cancelled'].includes(item.status)) {
          this.error.set(t('Телефон недоступний або замовлення вже завершено. Оновіть дані.')); return;
        }
        if (offer && (!candidate || candidate.id !== id || item.status !== 'Scheduled' || candidate.version !== item.version
          || candidate.alternativeStart !== offer.candidate.alternativeStart || candidate.alternativeFinish !== offer.candidate.alternativeFinish)) {
          this.error.set(t('Пропозиція змінилася. Оновіть дані.')); return;
        }
        if (reason === 'NewAppointment' && item.status === 'AwaitingInspection') {
          if (item.inspectionPerformed) this.reason.set('AwaitingAgreement');
          else if (item.needsReschedule) this.reason.set('ScheduleConflictOrReschedule');
        }
        this.offer.set(candidate);
        this.item.set(item);
      },
      error: (error: unknown) => {
        if (serial !== this.serial) return;
        this.loading.set(false);
        this.error.set(error instanceof HttpErrorResponse && error.status === 403
          ? t('Доступ заборонено або телефон клієнта недоступний. Оновіть дані.')
          : offer ? t('Не вдалося перевірити пропозиції.') : t('Не вдалося завантажити актуальні дані клієнта.'));
      },
    });
  }

  selectLanguage(language: Language) { this.language.set(language); this.languageChanged.emit(language); }
  chooseRepairDate() { if (this.saving()) return; this.close(); this.repairDateRequested.emit(); }
  close() { if (!this.saving()) this.dialog().nativeElement.close(); }
  closed() { this.serial++; this.item.set(null); }
  cancel(event: Event) { if (this.saving()) event.preventDefault(); }
  async copy(value: string) {
    const serial = this.serial;
    let status: string;
    try { await navigator.clipboard.writeText(value); status = t('Скопійовано.'); }
    catch { status = t('Не вдалося скопіювати. Виділіть текст і скопіюйте вручну.'); }
    if (serial === this.serial) this.copied.set(status);
  }

  confirm() {
    const item = this.item();
    if (!item || !this.canRecord() || this.loading() || this.saving() || this.error()) return;
    this.saving.set(true); this.error.set('');
    this.api.contact(item.id, this.reason(), { version: item.version, customerPhone: item.customerPhone, customerName: item.customerName })
      .pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
        next: () => { this.saving.set(false); this.close(); this.recorded.emit(); },
        error: (error: unknown) => {
          const status = error instanceof HttpErrorResponse ? error.status : null;
          if (status === 403 || status === 409) this.item.set(null);
          this.error.set(status === 409 ? t('Дані або стан замовлення змінилися. Закрийте вікно й відкрийте актуальні дані.')
            : t('Не вдалося зберегти відмітку. Перевірте доступ і з’єднання.'));
        },
      });
  }
}
