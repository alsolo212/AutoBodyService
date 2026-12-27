import { t } from '../../../core/i18n/locale';
import { AdminShell } from '../../../layout/admin-shell/admin-shell';
import { DOCUMENT, Location } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, Injector, afterNextRender, computed, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, NonNullableFormBuilder, ReactiveFormsModule, ValidatorFn, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Observable, Subject, catchError, debounceTime, finalize, of, switchMap, tap } from 'rxjs';
import { AppointmentStatus, forecastFinish, formatForecast, price, showActualRepairFinish, showActualRepairStart, statusLabel } from '../../appointments/appointments-api';
import { AdminAppointment, AdminAppointmentApi, ContactReason, TransitionChange } from './admin-appointment-api';
import { decimalLiteral } from '../../../shared/money/money';
import { kyivInput, kyivLocalToUtc, kyivOffsets } from './kyiv-date';
import { ConfirmDialog } from '../../../shared/confirm-dialog/confirm-dialog';
import { RepairCapacityApi, RepairPreview } from '../repair-capacity-api';
import { addCalendarDays, calendarDate, kyivDateKey, kyivNumeric } from '../../../shared/time/kyiv-time';
import { ManualContactDialog } from '../manual-contact-dialog/manual-contact-dialog';
import { RepairOffer } from '../repair-offer/repair-offer';
import { DelayPreview, RepairPlanningApi, ReschedulePreview } from '../repair-planning-api';
import { InspectionCalendarApi } from '../inspection-calendar/inspection-calendar-api';

const exactPrice: ValidatorFn = control => decimalLiteral(String(control.value ?? '')) === null ? { invalidAmount: true } : null;

const contactLabels: Record<ContactReason, string> = {
  get NewAppointment() { return t('Новий запис'); }, get ScheduleConflictOrReschedule() { return t('Конфлікт або перенесення огляду'); },
  get Agreement() { return t('Узгодження ремонту'); }, get ReadyForPayment() { return t('Готовність до оплати та видачі'); },
  get RepairDateConflict() { return t('Конфлікт дати ремонту'); }, get AwaitingAgreement() { return t('Очікує погодження'); },
};

@Component({ selector: 'app-admin-appointment-details', imports: [RouterLink, ReactiveFormsModule, AdminShell, ConfirmDialog, ManualContactDialog, RepairOffer], templateUrl: './appointment-details.html', styleUrl: './appointment-details.scss' })
export class AppointmentDetailsAdmin {
  protected readonly t = t;
  private readonly api = inject(AdminAppointmentApi);
  private readonly capacityApi = inject(RepairCapacityApi);
  private readonly planningApi = inject(RepairPlanningApi);
  private readonly calendarApi = inject(InspectionCalendarApi);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);
  private readonly location = inject(Location);
  private readonly router = inject(Router);
  private readonly navigation = this.router.currentNavigation();
  private readonly canGoBack = !!this.navigation?.previousNavigation && this.navigation.trigger === 'imperative' && !this.navigation.extras.replaceUrl;
  readonly backUrl = this.canGoBack ? this.navigation?.previousNavigation?.finalUrl?.toString() ?? '/admin/appointments' : '/admin/appointments';
  private readonly requests = new Subject<{ id: string; preserveDraft: boolean }>();
  private readonly cancelDialog = viewChild<ElementRef<HTMLDialogElement>>('cancelDialog');
  private readonly transitionDialog = viewChild<ConfirmDialog>('transitionDialog');
  private readonly correctionDialog = viewChild<ConfirmDialog>('correctionDialog');
  private readonly inspectionDialog = viewChild<ConfirmDialog>('inspectionDialog');
  private readonly contactDialog = viewChild.required(ManualContactDialog);
  private id = '';
  private boardActionHandled = false;
  goBack(event: MouseEvent) {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    if (this.canGoBack) this.location.back();
    else void this.router.navigateByUrl('/admin/appointments');
  }
  readonly item = signal<AdminAppointment | null>(null);
  readonly loading = signal(true);
  readonly error = signal<'session' | 'forbidden' | 'missing' | 'failed' | null>(null);
  readonly saving = signal(false);
  readonly actionError = signal('');
  readonly notice = signal('');
  readonly conflict = signal(false);
  readonly pendingTransition = signal<{ id: string; version: number; target: AppointmentStatus } | null>(null);
  readonly resumeCapacityWarning = signal('');
  readonly pendingInspection = signal<{ id: string; version: number; performed: boolean } | null>(null);
  readonly editingPlan = signal(false);
  readonly activeTab = signal<'actions' | 'contact' | 'history'>('actions');
  readonly editingDetails = signal(false);
  readonly detailsError = signal('');
  readonly detailsConflict = signal(false);
  readonly detailsForm = this.fb.group({
    make: ['', [Validators.required, Validators.maxLength(200)]], model: ['', [Validators.required, Validators.maxLength(200)]],
    vin: ['', Validators.maxLength(17)], registrationNumber: ['', Validators.maxLength(32)],
    problemDescription: ['', [Validators.required, Validators.maxLength(5000)]],
    customerName: ['', Validators.maxLength(200)], customerPhone: ['', Validators.maxLength(32)],
  });
  readonly copyMessage = signal('');
  readonly copyLocation = signal<'phone' | 'text'>('phone');
  readonly planForm = this.fb.group({
    price: ['', exactPrice],
    start: ['', Validators.required], startOffset: [''],
    finish: ['', Validators.required], finishOffset: [''], inspectionPerformed: [false],
  });
  readonly scheduleForm = this.fb.group({ start: ['', Validators.required], durationDays: [1, [Validators.required, Validators.min(1)]], price: ['', exactPrice], inspectionPerformed: [false], inspectionPerformedOn: [''], registrationNumber: ['', Validators.maxLength(32)] });
  readonly availability = signal<RepairPreview | null>(null);
  readonly availabilityError = signal('');
  private readonly previewRequests = new Subject<{ start: string; duration: number; recommend: boolean }>();
  readonly transitionForm = this.fb.group({ inspectionPerformed: [false], paymentReceived: [false], vehicleHandedOver: [false], registrationNumber: ['', Validators.maxLength(32)] });
  readonly registrationNumber = this.fb.control('', Validators.maxLength(32));
  readonly registrationForm = this.fb.group({ registrationNumber: this.registrationNumber });
  readonly editingRegistration = signal(false);
  readonly registrationConflict = signal(false);
  readonly registrationError = signal('');
  readonly cancelForm = this.fb.group({ reason: ['', [Validators.required, Validators.maxLength(500)]], outcome: this.fb.control<'' | 'cancel' | 'terminate'>(''), amount: [''], workplaceReleased: [false] });
  readonly pauseForm = this.fb.group({ reason: ['', [Validators.required, Validators.maxLength(500)]], start: ['', Validators.required], expectedReturn: ['', Validators.required], remainingWorkDays: new FormControl<number | null>(null, [Validators.required, Validators.min(1)]), workplaceReleased: [false] });
  private suggestedPauseDays: number | null = null;
  readonly pauseReturn = this.fb.control('', Validators.required);
  readonly editingPauseReturn = signal(false);
  readonly resumeFinish = this.fb.control('');
  readonly customerAgreed = this.fb.control(false);
  readonly priceReason = this.fb.control('', Validators.maxLength(1000));
  readonly correcting = signal(false);
  readonly correctionForm = this.fb.group({ target: this.fb.control<AppointmentStatus | ''>(''), reason: ['', [Validators.required, Validators.maxLength(500)]], date: [''], slot: [''] });
  readonly correctionSlots = signal<{ startUtc: string; endUtc: string }[]>([]);
  readonly slotMessage = signal('');
  readonly rescheduling = signal(false);
  readonly rescheduleForm = this.fb.group({ date: ['', Validators.required], slot: ['', Validators.required] });
  readonly rescheduleSlots = signal<{ startUtc: string; endUtc: string }[]>([]);
  readonly rescheduleMessage = signal('');
  readonly correctionTargets = computed<AppointmentStatus[]>(() => {
    const item = this.item(); if (!item) return [];
    if (item.status === 'Cancelled') {
      const previous = [...item.history].reverse().find(e => e.toStatus === 'Cancelled')?.fromStatus;
      return previous && previous !== 'Cancelled' && previous !== 'Completed' ? [previous] : [];
    }
    const seen = new Set(item.history.flatMap(e => [e.fromStatus, e.toStatus]));
    return (['AwaitingInspection', 'Scheduled', 'InProgress', 'Paused', 'AwaitingPayment'] as AppointmentStatus[]).filter(s => s !== item.status && seen.has(s));
  });
  get today() { return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date()); }
  get latestInspection() { const [y, m] = this.today.split('-').map(Number); return new Date(Date.UTC(y, m + 1, 0)).toISOString().slice(0, 10); }
  readonly editingPause = signal(false);
  readonly editingRepairConflict = signal(false);
  readonly repairMoveForm = this.fb.group({ start: ['', Validators.required], customerAgreed: [false] });
  readonly repairMovePreview = signal<ReschedulePreview | null>(null);
  readonly repairMoveLoading = signal(false);
  readonly repairMoveError = signal('');
  readonly delayFinish = this.fb.control('', Validators.required);
  readonly delayPreview = signal<DelayPreview | null>(null);
  readonly delayLoading = signal(false);
  readonly contactForm = this.fb.group({ reason: this.fb.control<ContactReason>('NewAppointment') });
  readonly planError = signal('');
  readonly cancelError = signal('');
  readonly terminal = computed(() => this.item()?.status === 'Completed' || this.item()?.status === 'Cancelled');
  readonly canReviseCancelledPlan = computed(() => {
    const item = this.item();
    return !!item && item.status === 'Cancelled' && !!item.inspectionPerformed && !!item.repairPlan &&
      this.correctionTargets().some(target => ['Scheduled', 'InProgress', 'Paused'].includes(target));
  });
  readonly canCancel = computed(() => ['AwaitingInspection', 'Scheduled', 'InProgress', 'Paused'].includes(this.item()?.status ?? ''));
  readonly nextStatus = computed<AppointmentStatus | null>(() => {
    switch (this.item()?.status) {
      case 'AwaitingInspection': return 'Scheduled';
      case 'Scheduled': return 'InProgress';
      case 'Paused': return 'InProgress';
      case 'InProgress': return 'AwaitingPayment';
      case 'AwaitingPayment': return 'Completed';
      default: return null;
    }
  });
  readonly format = (value: string) => kyivNumeric(value, true);
  openInspection() {
    const item = this.item();
    if (!item || item.status !== 'AwaitingInspection' || this.saving()) return;
    this.pendingInspection.set({ id: item.id, version: item.version, performed: !!item.inspectionPerformed });
    this.inspectionDialog()?.open();
  }
  confirmInspection() {
    const pending = this.pendingInspection();
    if (!pending || pending.id !== this.id || this.saving()) return;
    const request = pending.performed ? this.api.clearInspection(pending.id, pending.version) : this.api.recordInspection(pending.id, pending.version);
    this.run(request, pending.performed ? t('Позначку скасовано.') : t('Огляд проведено. Очікує погодження.'));
    this.pendingInspection.set(null);
  }
  readonly kyivDate = kyivNumeric;
  readonly showActualRepairStart = showActualRepairStart;
  readonly showActualRepairFinish = showActualRepairFinish;
  readonly forecastFinish = forecastFinish;
  readonly formatForecast = formatForecast;
  readonly calendarDate = calendarDate;
  readonly offsets = kyivOffsets;
  readonly status = statusLabel;
  readonly price = price;
  readonly contactLabels = contactLabels;
  readonly reasons = Object.keys(contactLabels) as ContactReason[];
  readonly suggestedReason = computed<ContactReason>(() => {
    if (this.item()?.status === 'AwaitingInspection' && this.item()?.inspectionPerformed) return 'AwaitingAgreement';
    switch (this.item()?.status) {
      case 'Scheduled': case 'InProgress': case 'Paused': return 'Agreement';
      case 'AwaitingPayment': return 'ReadyForPayment';
      default: return 'NewAppointment';
    }
  });
  contactText() {
    const item = this.item();
    const car = item ? ` ${item.make} ${item.model}` : '';
    const message: Record<ContactReason, string> = {
      NewAppointment: t('щодо запису на огляд автомобіля{0}', car),
      ScheduleConflictOrReschedule: t('щодо узгодження часу огляду автомобіля{0}', car),
      Agreement: t('щодо узгодження ремонту автомобіля{0}', car),
      ReadyForPayment: t('щодо оплати та видачі автомобіля{0}', car),
      RepairDateConflict: t('щодо перенесення ремонту автомобіля{0}', car),
      AwaitingAgreement: t('щодо погодження ремонту автомобіля{0}', car),
    };
    const reason = this.contactForm.controls.reason.value;
    return t('Вітаємо! Будь ласка, зв’яжіться з автосервісом {0}.', message[reason]);
  }

  constructor() {
    this.previewRequests.pipe(debounceTime(150), switchMap(request => this.capacityApi.preview(request.start, request.duration).pipe(
      tap(result => {
        const current = this.scheduleForm.getRawValue();
        if (current.start !== request.start || current.durationDays !== request.duration) return;
        this.availability.set(result); this.availabilityError.set('');
        if (request.recommend && result.nearestStart && result.nearestStart !== current.start) this.scheduleForm.controls.start.setValue(result.nearestStart);
      }), catchError(() => { this.availability.set(null); this.availabilityError.set(t('Не вдалося перевірити доступність. Перевірте дату та тривалість.')); return of(null); }),
    )), takeUntilDestroyed(this.destroyRef)).subscribe();
    this.repairMoveForm.controls.start.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => {
      this.repairMovePreview.set(null); this.repairMoveForm.controls.customerAgreed.setValue(false);
    });
    this.scheduleForm.controls.start.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.previewSchedule());
    this.scheduleForm.controls.durationDays.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.previewSchedule());
    this.planForm.controls.start.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.planForm.controls.startOffset.setValue(''));
    this.planForm.controls.finish.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.planForm.controls.finishOffset.setValue(''));
    this.requests.pipe(
      switchMap(request => {
        this.loading.set(true); this.error.set(null); this.item.set(null);
        return this.api.details(request.id).pipe(
        tap(item => {
          this.item.set(item);
          if (this.editingRepairConflict() && (item.status !== 'Scheduled' || !item.dateConflict)) {
            this.editingRepairConflict.set(false); this.repairMovePreview.set(null); this.repairMoveError.set('');
          }
          if (!request.preserveDraft) this.resetForms(item);
          if ((item.status === 'Completed' || item.status === 'Cancelled') && !this.canReviseCancelledPlan()) this.editingPlan.set(false);
          this.openBoardAction(item);
        }),
        catchError((error: unknown) => { this.error.set(this.loadError(error)); return of(null); }),
        finalize(() => this.loading.set(false)),
      ); }), takeUntilDestroyed(this.destroyRef),
    ).subscribe();
    this.route.paramMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(params => {
      this.id = params.get('id') ?? '';
      this.boardActionHandled = false;
      this.notice.set(''); this.conflict.set(false); this.actionError.set(''); this.editingPause.set(false); this.editingPauseReturn.set(false); this.editingRepairConflict.set(false); this.repairMovePreview.set(null); this.editingPlan.set(false); this.editingDetails.set(false); this.activeTab.set('actions'); this.saving.set(false);
      this.correcting.set(false); this.correctionSlots.set([]); this.slotMessage.set(''); this.correctionForm.reset();
      this.rescheduling.set(false); this.rescheduleSlots.set([]); this.rescheduleMessage.set('');
      this.load();
    });
  }

  load(preserveDraft = false) { if (!this.id) { this.loading.set(false); this.error.set('missing'); return; } this.requests.next({ id: this.id, preserveDraft }); }
  openReschedule() {
    const item = this.item();
    if (!item || item.status !== 'AwaitingInspection' || item.inspectionPerformed || this.saving()) return;
    const date = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(item.inspectionStartUtc));
    this.rescheduleForm.reset({ date: date >= this.today && date <= this.latestInspection ? date : this.today, slot: '' });
    this.rescheduling.set(true); this.loadRescheduleSlots();
  }
  loadRescheduleSlots() {
    const date = this.rescheduleForm.controls.date.value; const id = this.id;
    this.rescheduleForm.controls.slot.setValue(''); this.rescheduleSlots.set([]);
    if (!date || date < this.today || date > this.latestInspection) { this.rescheduleMessage.set(t('Оберіть дату в поточному або наступному місяці.')); return; }
    this.rescheduleMessage.set(t('Перевіряємо вільний час…'));
    this.calendarApi.available(date).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: result => {
      if (id !== this.id || date !== this.rescheduleForm.controls.date.value) return;
      this.rescheduleSlots.set(result.slots);
      this.rescheduleMessage.set(result.slots.length ? t('Оберіть новий вільний час.') : t('На цю дату вільного часу немає.'));
    }, error: () => { if (id === this.id && date === this.rescheduleForm.controls.date.value) this.rescheduleMessage.set(t('Не вдалося завантажити вільний час.')); } });
  }
  saveReschedule() {
    const item = this.item(); const value = this.rescheduleForm.getRawValue();
    if (!item || this.saving() || this.rescheduleForm.invalid || !this.rescheduleSlots().some(s => s.startUtc === value.slot)) {
      this.rescheduleMessage.set(t('Оберіть доступний час огляду.')); return;
    }
    this.run(this.api.rescheduleInspection(item.id, item.version, value.slot), t('Огляд перенесено.'), () => this.rescheduling.set(false), () => this.loadRescheduleSlots());
  }
  editPlan() {
    if ((this.terminal() && !this.canReviseCancelledPlan()) || this.saving()) return;
    this.editingPlan.set(true); this.planError.set(''); this.customerAgreed.setValue(false); this.priceReason.reset();
    if (this.item()?.status === 'AwaitingInspection') {
      const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
      this.scheduleForm.reset({ start: today, durationDays: 1, price: this.item()?.repairPlan?.agreedPriceExact ?? '', inspectionPerformed: false, inspectionPerformedOn: today, registrationNumber: this.item()?.registrationNumber ?? '' }, { emitEvent: false });
      this.availability.set(null); this.previewRequests.next({ start: today, duration: 1, recommend: true });
    }
  }
  previewSchedule() {
    const { start, durationDays } = this.scheduleForm.getRawValue();
    this.availability.set(null);
    if (start && Number.isSafeInteger(durationDays) && durationDays > 0) {
      this.availabilityError.set(''); this.previewRequests.next({ start, duration: durationDays, recommend: false });
    } else this.availabilityError.set(t('Оберіть дату та додатну цілу тривалість.'));
  }
  useNearest() { const date = this.availability()?.nearestStart; if (date) this.scheduleForm.controls.start.setValue(date); }
  selectTab(tab: 'actions' | 'contact' | 'history', focus = false) {
    this.activeTab.set(tab);
    if (focus) this.document.getElementById(`detail-tab-${tab}`)?.focus();
  }
  tabKey(event: KeyboardEvent) {
    const tabs = ['actions', 'contact', 'history'] as const;
    const index = tabs.indexOf(this.activeTab());
    const next = event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 :
      event.key === 'ArrowRight' ? (index + 1) % tabs.length : event.key === 'ArrowLeft' ? (index + tabs.length - 1) % tabs.length : -1;
    if (next >= 0) { event.preventDefault(); this.selectTab(tabs[next], true); }
  }
  editDetails() {
    const item = this.item(); if (!item || this.saving()) return;
    this.detailsForm.reset({ make: item.make, model: item.model, vin: item.vin ?? '', registrationNumber: item.registrationNumber ?? '',
      problemDescription: item.problemDescription, customerName: item.customerName, customerPhone: item.customerPhone });
    this.detailsError.set(''); this.detailsConflict.set(false); this.editingDetails.set(true);
  }
  closeDetails() { this.editingDetails.set(false); this.detailsError.set(''); this.detailsConflict.set(false); this.conflict.set(false); }
  saveDetails() {
    const item = this.item(); if (!item || this.saving()) return;
    this.detailsForm.markAllAsTouched(); const data = this.detailsForm.getRawValue();
    const vin = data.vin.trim().toUpperCase();
    if (this.detailsForm.invalid || !data.make.trim() || !data.model.trim() || !data.problemDescription.trim() ||
        (vin && !/^[A-HJ-NPR-Z0-9]{17}$/.test(vin)) || (item.isGuest && (!data.customerName.trim() || !data.customerPhone.trim()))) {
      this.detailsError.set(t('Перевірте дані автомобіля, VIN, опис проблеми та контактні дані.')); return;
    }
    const body = { version: item.version, make: data.make.trim(), model: data.model.trim(), vin: vin || null,
      registrationNumber: data.registrationNumber.trim() || null, problemDescription: data.problemDescription.trim(),
      ...(item.isGuest ? { customerName: data.customerName.trim(), customerPhone: data.customerPhone.trim() } : {}) };
    this.detailsError.set('');
    this.run(this.api.correctDetails(this.id, body), t('Дані замовлення збережено.'), () => this.editingDetails.set(false),
      () => this.detailsConflict.set(true), message => this.detailsError.set(message));
  }
  editRegistration() { this.registrationError.set(''); this.registrationConflict.set(false); this.registrationNumber.setValue(this.item()?.registrationNumber ?? ''); this.editingRegistration.set(true); }
  closeRegistration() { this.editingRegistration.set(false); this.registrationError.set(''); if (this.registrationConflict()) this.conflict.set(false); this.registrationConflict.set(false); }
  saveRegistration() {
    const item = this.item(); if (!item || this.saving()) return;
    if (this.registrationNumber.invalid || /[\x00-\x1f\x7f-\x9f]/.test(this.registrationNumber.value)) { this.registrationError.set(t('Перевірте номер автомобіля (до 32 символів, без керівних символів).')); return; }
    this.registrationError.set('');
    this.run(this.api.setRegistrationNumber(this.id, item.version, this.registrationNumber.value.trim() || null), t('Номер автомобіля збережено.'), () => this.editingRegistration.set(false), () => this.registrationConflict.set(true), message => this.registrationError.set(message));
  }
  schedule() {
    const item = this.item(); if (!item || this.saving()) return;
    this.scheduleForm.markAllAsTouched();
    const data = this.scheduleForm.getRawValue(); const amount = decimalLiteral(data.price);
    if (this.scheduleForm.invalid || !Number.isSafeInteger(data.durationDays) || !amount || (!item.inspectionPerformed && (!data.inspectionPerformed || !data.inspectionPerformedOn || data.inspectionPerformedOn > this.today)) || !this.availability()?.fits) {
      this.planError.set(t('Перевірте доступність, тривалість, вартість і підтвердження огляду.')); return;
    }
    this.planError.set('');
    const changed = !!item.repairPlan && decimalLiteral(item.repairPlan.agreedPriceExact) !== amount;
    if (changed && (!this.priceReason.value.trim() || this.priceReason.invalid)) { this.planError.set(t('Вкажіть причину зміни вартості.')); return; }
    const { inspectionPerformedOn, ...rest } = data;
    this.run(this.api.schedule(this.id, { ...rest, version: item.version, price: amount, ...(!item.inspectionPerformed ? { inspectionPerformedOn } : {}), ...(changed ? { priceReason: this.priceReason.value.trim() } : {}) }), t('Ремонт заплановано.'));
  }
  openPause() {
    const item = this.item(); if (!item || item.status !== 'InProgress' || item.activePause || this.saving()) return;
    this.actionError.set('');
    this.pauseForm.reset({ reason: '', start: this.today, expectedReturn: addCalendarDays(this.today, 1) ?? '', remainingWorkDays: item.suggestedRemainingWorkDays ?? null, workplaceReleased: false });
    this.suggestedPauseDays = item.suggestedRemainingWorkDays ?? null;
    this.editingPause.set(true);
  }
  pauseStartChanged() {
    const item = this.item(), start = this.pauseForm.controls.start.value;
    if (!item?.repairPlan || !start || this.pauseForm.controls.remainingWorkDays.value !== this.suggestedPauseDays) return;
    const finish = kyivDateKey(forecastFinish(item.repairPlan));
    const days = Math.floor((Date.parse(`${finish}T00:00:00Z`) - Date.parse(`${start}T00:00:00Z`)) / 86400000) + 1;
    this.suggestedPauseDays = Number.isFinite(days) && days > 0 ? days : null;
    this.pauseForm.controls.remainingWorkDays.setValue(this.suggestedPauseDays);
  }
  pauseFinish(): string | null {
    const { expectedReturn, remainingWorkDays } = this.pauseForm.getRawValue();
    return remainingWorkDays === null ? null : addCalendarDays(expectedReturn, remainingWorkDays - 1);
  }
  pauseRepair() {
    const item = this.item(); if (!item || item.status !== 'InProgress' || this.saving()) return;
    const value = this.pauseForm.getRawValue(); this.pauseForm.markAllAsTouched();
    if (this.pauseForm.invalid || !value.reason.trim() || value.start < this.today || value.expectedReturn <= value.start || value.remainingWorkDays === null || !this.pauseFinish()) {
      this.actionError.set(t('Вкажіть причину, майбутню дату відновлення та додатний цілий залишок роботи.')); return;
    }
    this.run(this.api.pause(this.id, { ...value, workplaceReleased: value.start === this.today && value.workplaceReleased, remainingWorkDays: value.remainingWorkDays, reason: value.reason.trim(), version: item.version }), value.start > this.today ? t('Паузу заплановано.') : t('Ремонт призупинено.'), () => this.editingPause.set(false));
  }
  cancelScheduledPause() { const item = this.item(); if (item?.activePause?.isScheduled && !this.saving()) this.run(this.api.cancelScheduledPause(this.id, item.version), t('Заплановану паузу скасовано.')); }
  releasePauseWorkplace() { const item = this.item(); if (item?.status === 'Paused' && item.activePause && !item.activePause.workplaceReleased && !this.saving()) this.run(this.api.releasePauseWorkplace(this.id, item.version), t('Робоче місце звільнено.')); }
  openPauseReturn() {
    const pause = this.item()?.activePause; if (!pause || this.saving()) return;
    this.actionError.set(''); this.pauseReturn.setValue(pause.expectedReturn < this.today ? this.today : pause.expectedReturn);
    this.editingPauseReturn.set(true);
  }
  savePauseReturn() {
    const item = this.item(), pause = item?.activePause, date = this.pauseReturn.value;
    if (!item || !pause || this.saving()) return;
    if (!date || date < this.today || date <= pause.startedOn || !addCalendarDays(date, 0)) {
      this.actionError.set(t('Оберіть дату відновлення не раніше сьогодні та після початку паузи.')); return;
    }
    this.run(this.api.changePauseReturn(this.id, item.version, date), t('Дату відновлення змінено.'), () => this.editingPauseReturn.set(false));
  }
  resumeMinimum(): string | null {
    const item = this.item(), pause = item?.activePause, plan = item?.repairPlan;
    if (!pause || !plan) return null;
    const forecast = kyivDateKey(forecastFinish(plan));
    const remaining = pause.remainingWorkDays ?? Math.max(1, Math.round((Date.parse(`${forecast}T00:00:00Z`) - Date.parse(`${pause.expectedReturn}T00:00:00Z`)) / 86400000) + 1);
    const minimum = addCalendarDays(this.today, remaining - 1);
    return minimum && minimum > forecast ? minimum : null;
  }
  openRepairReschedule() {
    const item = this.item(); if (!item || item.status !== 'Scheduled' || !item.dateConflict || this.saving()) return;
    this.selectTab('actions'); this.editingPlan.set(false); this.editingRepairConflict.set(true);
    this.repairMoveForm.reset({ start: '', customerAgreed: false }); this.repairMoveError.set('');
    this.loadRepairMovePreview();
    const id = this.id;
    afterNextRender(() => {
      if (this.id !== id || !this.editingRepairConflict()) return;
      this.document.getElementById('repair-move-start')?.focus();
    }, { injector: this.injector });
  }
  loadRepairMovePreview() {
    const item = this.item(), id = this.id, start = this.repairMoveForm.controls.start.value;
    if (!item || this.repairMoveLoading() || this.saving()) return;
    this.repairMovePreview.set(null); this.repairMoveError.set(''); this.repairMoveLoading.set(true);
    this.planningApi.reschedulePreview(id, start || undefined).pipe(finalize(() => this.repairMoveLoading.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: preview => {
        if (id !== this.id || start !== this.repairMoveForm.controls.start.value) return;
        if (!start && preview.alternativeStart) {
          this.repairMoveForm.controls.start.setValue(preview.alternativeStart, { emitEvent: false });
        }
        this.repairMovePreview.set(preview);
      },
      error: (error: unknown) => {
        if (id !== this.id) return;
        if (error instanceof HttpErrorResponse && error.status === 409) {
          this.repairMoveError.set(t('Конфлікт уже усунуто або замовлення змінилося.'));
          this.actionError.set(t('Конфлікт уже усунуто або замовлення змінилося. Дані оновлено.'));
          this.load(true);
        } else this.repairMoveError.set(t('Не вдалося перевірити доступність. Спробуйте ще раз.'));
      },
    });
  }
  saveRepairReschedule() {
    const item = this.item(), preview = this.repairMovePreview(), value = this.repairMoveForm.getRawValue();
    if (!item || this.saving()) return;
    if (!preview || preview.version !== item.version || !preview.fits || preview.selectedStart !== value.start || !value.customerAgreed) {
      this.repairMoveError.set(t('Перевірте обрану дату та підтвердіть згоду клієнта.')); return;
    }
    this.run(this.planningApi.reschedule(this.id, item.version, value.start), t('Узгоджену дату ремонту змінено.'),
      () => { this.editingRepairConflict.set(false); this.repairMovePreview.set(null); },
      () => { this.repairMoveForm.controls.customerAgreed.setValue(false); this.repairMovePreview.set(null); this.repairMoveError.set(t('Доступність змінилася. Перевірте оновлений варіант і знову погодьте дату з клієнтом.')); });
  }
  previewDelay() {
    const finish = this.delayFinish.value, id = this.id;
    if (!finish || this.delayLoading() || this.saving()) return;
    this.delayPreview.set(null); this.actionError.set(''); this.delayLoading.set(true);
    this.planningApi.delayPreview(id, finish).pipe(finalize(() => this.delayLoading.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => { if (this.id === id && this.delayFinish.value === finish) this.delayPreview.set(result); },
      error: () => this.actionError.set(t('Не вдалося перевірити затримку. Нова дата має бути пізнішою.')),
    });
  }
  saveDelay() {
    const item = this.item(), preview = this.delayPreview();
    if (!item || !preview || preview.finish !== this.delayFinish.value || this.saving()) return;
    this.run(this.planningApi.delay(this.id, item.version, preview), t('Затримку збережено. Перевірте конфлікти та зв’яжіться з клієнтами.'));
    this.delayPreview.set(null);
  }
  closePlan() { this.editingPlan.set(false); this.planError.set(''); if (this.item()) this.fillPlan(this.item()!); }
  savePlan() {
    const item = this.item(); if (!item || item.status === 'AwaitingInspection' || (this.terminal() && !this.canReviseCancelledPlan()) || this.saving()) return;
    this.planForm.markAllAsTouched(); this.planError.set('');
    const data = this.planForm.getRawValue();
    const startLocal = `${data.start}T00:00`, finishLocal = `${data.finish}T00:00`;
    const start = kyivLocalToUtc(startLocal, kyivOffsets(startLocal)[0] ?? ''), finish = kyivLocalToUtc(finishLocal, kyivOffsets(finishLocal)[0] ?? '');
    const amount = decimalLiteral(data.price);
    if (amount === null) { this.planError.set(t('Вкажіть невід’ємну вартість, яку можна точно зберегти. Перевірте кількість цифр.')); return; }
    if (this.planForm.invalid || !start || !finish || Date.parse(finish) < Date.parse(start)) {
      this.planError.set(t('Перевірте дати за Києвом; завершення не може бути раніше початку.')); return;
    }
    const old = item.repairPlan;
    const calendarChanged = !!old && (data.start !== kyivDateKey(old.plannedStartUtc) || data.finish !== kyivDateKey(old.estimatedFinishUtc));
    const plannedStartUtc = old && !calendarChanged ? old.plannedStartUtc : start;
    const estimatedFinishUtc = old && !calendarChanged ? old.estimatedFinishUtc : finish;
    const datesChanged = !!old && (Date.parse(plannedStartUtc) !== Date.parse(old.plannedStartUtc) || Date.parse(estimatedFinishUtc) !== Date.parse(old.estimatedFinishUtc));
    const priceChanged = !!old && decimalLiteral(old.agreedPriceExact) !== amount;
    if (priceChanged && (!this.priceReason.value.trim() || this.priceReason.invalid)) { this.planError.set(t('Вкажіть причину зміни вартості.')); return; }
    if ((item.status === 'Scheduled' || item.status === 'Cancelled') && datesChanged && !this.customerAgreed.value) { this.planError.set(t('Підтвердіть, що нові дати погоджено з клієнтом.')); return; }
    this.run(this.api.plan(this.id, { version: item.version, price: amount,
      plannedStartUtc, estimatedFinishUtc,
      inspectionPerformed: data.inspectionPerformed, ...(calendarChanged ? { calendarDatesOnly: true } : {}), ...(priceChanged ? { priceReason: this.priceReason.value.trim() } : {}), ...((item.status === 'Scheduled' || item.status === 'Cancelled') && datesChanged ? { customerAgreed: true } : {}) }), t('Узгоджені дані збережено.'));
  }
  openCorrection() {
    const item = this.item(); if (!item || !this.correctionTargets().length) return;
    this.correcting.set(true); this.correctionForm.reset({ target: this.correctionTargets()[0], reason: '', date: '', slot: '' });
    this.correctionSlots.set([]); this.slotMessage.set('');
    if (item.status === 'Cancelled' && !item.inspectionPerformed) {
      const date = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(item.inspectionStartUtc));
      if (date >= this.today && date <= this.latestInspection) { this.correctionForm.controls.date.setValue(date); this.loadCorrectionSlots(); }
      else this.slotMessage.set(t('Попередній час уже недоступний. Оберіть іншу дату та вільний час.'));
    }
  }
  loadCorrectionSlots() {
    const date = this.correctionForm.controls.date.value; this.correctionForm.controls.slot.setValue(''); this.correctionSlots.set([]);
    if (!date || date < this.today || date > this.latestInspection) { this.slotMessage.set(t('Оберіть дату в поточному або наступному місяці.')); return; }
    this.slotMessage.set(t('Перевіряємо вільний час…'));
    this.calendarApi.available(date).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ next: result => {
      if (this.correctionForm.controls.date.value !== date) return;
      this.correctionSlots.set(result.slots);
      const old = this.item()?.inspectionStartUtc;
      if (old && result.slots.some(s => Date.parse(s.startUtc) === Date.parse(old))) { this.correctionForm.controls.slot.setValue(result.slots.find(s => Date.parse(s.startUtc) === Date.parse(old))!.startUtc); this.slotMessage.set(t('Попередній час вільний.')); }
      else this.slotMessage.set(result.slots.length ? t('Попередній час недоступний. Оберіть інший вільний час.') : t('На цю дату вільного часу немає. Оберіть іншу дату.'));
    }, error: () => this.slotMessage.set(t('Не вдалося перевірити вільний час.')) });
  }
  requestCorrection() {
    const item = this.item(), value = this.correctionForm.getRawValue();
    if (item?.status === 'Scheduled' && value.target === 'InProgress' && !item.registrationNumber) {
      this.actionError.set(t('Перед поверненням у роботу додайте номер автомобіля в деталях замовлення.')); return;
    }
    if (!item || !value.target || !this.correctionTargets().includes(value.target) || !value.reason.trim() || this.correctionForm.invalid || (item.status === 'Cancelled' && !item.inspectionPerformed && !value.slot)) {
      this.actionError.set(t('Оберіть допустимий етап, вкажіть причину та, для відновлення, вільний час огляду.')); return;
    }
    this.actionError.set(''); this.correctionDialog()?.open();
  }
  confirmCorrection() {
    const item = this.item(), value = this.correctionForm.getRawValue();
    if (!item || !value.target || this.saving()) return;
    this.run(this.api.correctStatus(this.id, { version: item.version, target: value.target, reason: value.reason.trim(), confirmed: true,
      ...(item.status === 'Cancelled' && !item.inspectionPerformed ? { inspectionStartUtc: value.slot } : {}) }), t('Етап виправлено.'), () => this.correcting.set(false));
  }
  advance() {
    const item = this.item(), target = this.nextStatus(); if (!item || !target || this.saving()) return;
    const facts = this.transitionForm.getRawValue();
    if (target === 'Scheduled') { this.editPlan(); return; }
    if (target === 'Completed' && (!facts.paymentReceived || !facts.vehicleHandedOver)) { this.actionError.set(t('Підтвердіть оплату і передачу автомобіля клієнту.')); return; }
    if (item.status === 'Scheduled' && target === 'InProgress' && !item.registrationNumber && (!facts.registrationNumber.trim() || this.transitionForm.controls.registrationNumber.invalid)) {
      this.actionError.set(t('Вкажіть номер автомобіля перед початком ремонту.')); return;
    }
    const command: TransitionChange = { version: item.version, target, inspectionPerformed: facts.inspectionPerformed, paymentReceived: facts.paymentReceived, vehicleHandedOver: facts.vehicleHandedOver,
      ...(item.status === 'Scheduled' && !item.registrationNumber ? { registrationNumber: facts.registrationNumber.trim() } : {}) };
    this.run(item.status === 'Paused' ? this.api.resume(this.id, item.version, this.resumeMinimum() ? this.resumeFinish.value : undefined) : this.api.transition(this.id, command), item.status === 'Paused' ? t('Роботу відновлено.') : t('Статус замовлення оновлено.'));
  }
  requestAdvance() {
    const target = this.nextStatus(), item = this.item();
    if (!item || !target || this.saving()) return;
    if (item.status === 'Scheduled' && !item.registrationNumber && (!this.transitionForm.controls.registrationNumber.value.trim() || this.transitionForm.controls.registrationNumber.invalid)) {
      this.actionError.set(t('Вкажіть номер автомобіля перед початком ремонту.')); return;
    }
    const resumeMinimum = item.status === 'Paused' ? this.resumeMinimum() : null;
    if (resumeMinimum && (!addCalendarDays(this.resumeFinish.value, 0) || this.resumeFinish.value < resumeMinimum)) {
      this.actionError.set(t('Уточніть прогноз готовності: не раніше {0}.', calendarDate(resumeMinimum))); return;
    }
    if (target === 'InProgress' || target === 'AwaitingPayment') {
      this.resumeCapacityWarning.set('');
      if (item.status === 'Paused' && item.activePause?.workplaceReleased) {
        const id = this.id;
        this.saving.set(true);
        this.capacityApi.overview(this.today).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
          next: load => {
            if (this.id !== id || this.item()?.version !== item.version) return;
            if (load.workplaces !== null && load.inProgress >= load.workplaces)
              this.resumeCapacityWarning.set(t('Після відновлення кількість зайнятих місць перевищить кількість робочих місць.'));
            this.pendingTransition.set({ id, version: item.version, target });
            this.transitionDialog()?.open();
          },
          error: () => this.actionError.set(t('Не вдалося перевірити зайнятість робочих місць. Спробуйте ще раз.')),
        });
      } else {
        this.pendingTransition.set({ id: this.id, version: item.version, target });
        this.transitionDialog()?.open();
      }
    }
    else this.advance();
  }
  confirmAdvance() {
    const pending = this.pendingTransition(); this.pendingTransition.set(null);
    if (!pending || this.id !== pending.id || this.item()?.version !== pending.version || this.nextStatus() !== pending.target) {
      this.actionError.set(t('Замовлення змінилося. Перевірте актуальний стан.')); return;
    }
    this.advance();
  }
  openCancel() { if (!this.canCancel() || this.saving()) return; this.cancelError.set(''); this.cancelDialog()?.nativeElement.showModal(); }
  closeCancel() { this.cancelDialog()?.nativeElement.close(); }
  confirmCancel() {
    const item = this.item(); if (!item || !this.canCancel() || this.saving()) return;
    this.cancelForm.markAllAsTouched(); const value = this.cancelForm.getRawValue(); const reason = value.reason.trim();
    if (!reason || reason.length > 500) { this.cancelError.set(t('Вкажіть причину (до 500 символів).')); return; }
    const active = item.status === 'InProgress' || item.status === 'Paused';
    if (active && !value.outcome) { this.cancelError.set(t('Оберіть результат для ремонту.')); return; }
    if (active && !value.workplaceReleased) { this.cancelError.set(t('Підтвердіть, що автомобіль прибрано з робочого місця.')); return; }
    if (active && value.outcome === 'terminate') {
      const amount = decimalLiteral(value.amount);
      if (!amount || !/[1-9]/.test(amount)) { this.cancelError.set(t('Вкажіть додатну точну погоджену вартість виконаних робіт.')); return; }
      this.closeCancel(); this.run(this.api.terminate(this.id, item.version, amount, reason), t('Ремонт припинено. Замовлення очікує оплати.'));
      return;
    }
    this.closeCancel(); this.run(this.api.cancel(this.id, item.version, reason, active && value.workplaceReleased), t('Замовлення скасовано.'));
  }
  markContact() {
    if (!this.item() || this.terminal() || this.saving()) return;
    this.contactDialog().open(this.id, this.contactForm.getRawValue().reason, this.item()!);
  }
  contactRecorded() { this.notice.set(t('Ручний контакт зафіксовано.')); this.load(true); }
  async copy(value: string, location: 'phone' | 'text') {
    this.copyLocation.set(location);
    try { await navigator.clipboard.writeText(value); this.copyMessage.set(t('Скопійовано.')); }
    catch { this.copyMessage.set(t('Не вдалося скопіювати. Виділіть текст і скопіюйте вручну.')); }
  }
  private run(action: Observable<void>, message: string, onSuccess?: () => void, onConflict?: () => void, onError?: (message: string) => void) {
    const id = this.id; this.saving.set(true); this.actionError.set(''); this.notice.set(''); this.conflict.set(false); this.registrationConflict.set(false);
    action.pipe(finalize(() => { if (this.id === id) this.saving.set(false); }), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { if (this.id !== id) return; onSuccess?.(); this.notice.set(message); this.editingPlan.set(false); this.load(); },
      error: (error: unknown) => {
        if (this.id !== id) return;
        if (error instanceof HttpErrorResponse && error.status === 409) {
          const refreshSchedule = this.editingPlan() && this.item()?.status === 'AwaitingInspection';
          this.conflict.set(true); onConflict?.(); this.transitionForm.reset(); this.load(true);
          if (refreshSchedule) this.previewSchedule();
          if (this.correcting() && this.correctionForm.controls.date.value) this.loadCorrectionSlots();
          return;
        }
        if (error instanceof HttpErrorResponse && [401, 403].includes(error.status)) {
          this.item.set(null); this.error.set(this.loadError(error)); return;
        }
        const errorMessage = error instanceof HttpErrorResponse && error.status === 403 ? t('Доступ заборонено.') :
          error instanceof HttpErrorResponse && error.status === 404 ? t('Не вдалося виконати дію. Перевірте доступність сервісу та повторіть спробу.') :
          error instanceof HttpErrorResponse && error.status === 401 ? t('Сесію завершено. Увійдіть знову.') :
          error instanceof HttpErrorResponse && error.status === 400 ? t('Перевірте введені дані.') : t('Не вдалося виконати дію. Перевірте стан замовлення та з’єднання.');
        if (onError) onError(errorMessage); else this.actionError.set(errorMessage);
        if (error instanceof HttpErrorResponse && error.status === 404) this.load(true);
      },
    });
  }
  private loadError(error: unknown): 'session' | 'forbidden' | 'missing' | 'failed' {
    return error instanceof HttpErrorResponse && error.status === 401 ? 'session' : error instanceof HttpErrorResponse && error.status === 403 ? 'forbidden' : error instanceof HttpErrorResponse && error.status === 404 ? 'missing' : 'failed';
  }
  openMenuAction(action: 'edit-plan' | 'correct' | 'delay' | 'pause') {
    const item = this.item();
    if (!item || this.saving()) return;
    this.selectTab('actions');
    if (action === 'edit-plan' && !this.editingPlan()) this.editPlan();
    if (action === 'correct' && !this.correcting()) this.openCorrection();
    if (action === 'pause' && !this.editingPause()) this.openPause();
    const target = action === 'edit-plan' ? 'plan-price' : action === 'correct' ? 'correction-target' : action === 'pause' ? 'pause-reason' : 'delay-finish';
    const id = this.id;
    afterNextRender(() => {
      if (this.id !== id) return;
      const element = this.document.getElementById(target);
      element?.scrollIntoView?.({ block: 'center' });
      element?.focus();
    }, { injector: this.injector });
  }
  private openBoardAction(item: AdminAppointment) {
    if (this.boardActionHandled) return;
    const action = this.route.snapshot?.queryParamMap?.get('action');
    if (!action) return;
    this.boardActionHandled = true;
    const version = this.route.snapshot.queryParamMap.get('version');
    if (!version || !/^\d+$/.test(version) || Number(version) !== item.version) { this.conflict.set(true); return; }
    const allowed = (action === 'plan' && item.status === 'AwaitingInspection' && !item.repairPlan)
      || (action === 'schedule' && item.status === 'AwaitingInspection' && !!item.repairPlan)
      || (action === 'complete' && item.status === 'AwaitingPayment')
      || (action === 'resume' && item.status === 'Paused')
      || (action === 'start' && item.status === 'Scheduled')
      || (action === 'reschedule' && item.status === 'AwaitingInspection' && !item.inspectionPerformed)
      || (action === 'repair-reschedule' && item.status === 'Scheduled' && !!item.dateConflict)
      || (action === 'edit-plan' && ['Scheduled', 'InProgress', 'Paused', 'AwaitingPayment'].includes(item.status))
      || (action === 'correct' && ['Scheduled', 'InProgress', 'Paused', 'AwaitingPayment'].includes(item.status) && this.correctionTargets().length > 0)
      || (action === 'delay' && ['InProgress', 'Paused'].includes(item.status))
      || (action === 'pause' && item.status === 'InProgress' && !item.activePause)
      || (action === 'cancel' && this.canCancel());
    if (!allowed) { this.conflict.set(true); return; }
    if (action === 'edit-plan' || action === 'correct' || action === 'delay' || action === 'pause') { this.openMenuAction(action); return; }
    if (action === 'plan' || action === 'schedule') this.editPlan();
    if (action === 'reschedule') this.openReschedule();
    if (action === 'repair-reschedule') this.openRepairReschedule();
    const id = this.id;
    afterNextRender(() => {
      if (this.id !== id || this.item()?.version !== item.version) return;
      if (action === 'cancel') this.openCancel();
      else this.document.getElementById(action === 'repair-reschedule' ? 'repair-move-start' : action === 'reschedule' ? 'reschedule-date' : action === 'plan' || action === 'schedule' ? 'schedule-start' : action === 'start' && !item.registrationNumber ? 'transition-registration' : 'next-heading')?.focus();
    }, { injector: this.injector });
  }
  private resetForms(item: AdminAppointment) {
    this.fillPlan(item); this.transitionForm.reset(); this.resumeFinish.reset(); this.cancelForm.reset(); this.editingRegistration.set(false); this.planError.set(''); this.cancelError.set('');
    const reason: ContactReason = item.status === 'Scheduled' || item.status === 'InProgress' || item.status === 'Paused' ? 'Agreement' : item.status === 'AwaitingPayment' ? 'ReadyForPayment' : 'NewAppointment';
    this.contactForm.setValue({ reason });
  }
  private fillPlan(item: AdminAppointment) {
    const start = item.repairPlan ? kyivInput(item.repairPlan.plannedStartUtc) : { local: '', offset: '' };
    const finish = item.repairPlan ? kyivInput(item.repairPlan.estimatedFinishUtc) : { local: '', offset: '' };
    this.planForm.reset({ price: item.repairPlan?.agreedPriceExact ?? '', start: start.local.slice(0, 10), startOffset: start.offset, finish: finish.local.slice(0, 10), finishOffset: finish.offset, inspectionPerformed: false });
  }
}
