import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { vi } from 'vitest';
import { By } from '@angular/platform-browser';
import { ManualContactDialog } from '../manual-contact-dialog/manual-contact-dialog';
import { AppointmentDetailsAdmin } from './appointment-details';
import { AdminAppointment } from './admin-appointment-api';
import { kyivInput, kyivLocalToUtc, kyivWithOffset } from './kyiv-date';

const base: AdminAppointment = {
  id: 'order-1', vin: '1HGCM82633A123456', make: 'Тест', model: 'Авто', problemDescription: 'Пошкоджено двері',
  customerName: 'Клієнт', customerPhone: '+380000000001', inspectionStartUtc: '2026-10-25T00:30:00Z', status: 'AwaitingInspection', version: 41,
  history: [{ fromStatus: null, toStatus: 'AwaitingInspection', changedAtUtc: '2026-01-01T10:00:00Z', actorName: 'Клієнт', reason: null }],
  repairPlan: null, participants: null, assignments: null, manualContacts: [], paymentConfirmation: null,
};
const plan = { agreedPriceExact: '1250.5', currency: 'UAH', plannedStartUtc: '2026-10-25T00:30:00Z', estimatedFinishUtc: '2026-10-25T01:30:00Z' };

describe('Kyiv date conversion', () => {
  it('distinguishes both autumn instants and rejects spring gaps and wrong offsets', () => {
    expect(kyivLocalToUtc('2026-10-25T03:30', '+03:00')).toBe('2026-10-25T00:30:00.000Z');
    expect(kyivLocalToUtc('2026-10-25T03:30', '+02:00')).toBe('2026-10-25T01:30:00.000Z');
    expect(kyivLocalToUtc('2026-03-29T03:30', '+02:00')).toBeNull();
    expect(kyivLocalToUtc('2026-03-29T03:30', '+03:00')).toBeNull();
    expect(kyivLocalToUtc('2026-07-01T12:00', '+02:00')).toBeNull();
    expect(kyivInput('2026-10-25T01:30:00Z')).toEqual({ local: '2026-10-25T03:30:00', offset: '+02:00' });
    expect(kyivWithOffset('2026-10-25T00:30:00Z')).toContain('UTC+03:00');
    expect(kyivWithOffset('2026-10-25T01:30:00Z')).toContain('UTC+02:00');
  });
});

describe('administrative appointment details', () => {
  let http: HttpTestingController;
  let params: BehaviorSubject<ReturnType<typeof convertToParamMap>>;
  let snapshot: { queryParamMap: ReturnType<typeof convertToParamMap> };
  beforeEach(() => {
    params = new BehaviorSubject(convertToParamMap({ id: 'order-1' }));
    snapshot = { queryParamMap: convertToParamMap({}) };
    TestBed.configureTestingModule({ imports: [AppointmentDetailsAdmin], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting(), { provide: ActivatedRoute, useValue: { paramMap: params, snapshot } }] });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => {
    http.match('/api/admin/dashboard/navigation-counts').forEach(request => request.flush({ workspace: 0, orders: 0 }));
    http.verify(); vi.unstubAllGlobals(); vi.useRealTimers();
  });
  function create(item: AdminAppointment = base) {
    const fixture = TestBed.createComponent(AppointmentDetailsAdmin); fixture.detectChanges();
    http.expectOne('/api/appointments/order-1').flush(item); fixture.detectChanges();
    return fixture;
  }
  function token() { http.expectOne('/api/auth/antiforgery').flush(null); }

  it('warns before resuming a released pause when regular workplaces are full', () => {
    const pause = { id: 'pause-1', reason: 'Деталі', durationDays: 2, workplaceReleased: true, startedOn: '2026-12-18', expectedReturn: '2026-12-22', remainingWorkDays: 1 };
    const fixture = create({ ...base, status: 'Paused', repairPlan: { ...plan, forecastFinishUtc: '2026-12-24T22:00:00Z' }, activePause: pause });
    http.expectOne('/api/admin/repair-planning/pause/pause-1/offer').flush({ pauseId: 'pause-1', candidate: null, expectedReturn: pause.expectedReturn, bufferDays: 2 });
    const component = fixture.componentInstance; vi.spyOn(component, 'today', 'get').mockReturnValue('2026-12-20');
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="detail-transition-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); component.requestAdvance();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 2, inProgress: 2, additionalOrders: 3, days: [] }); fixture.detectChanges();
    expect(dialog.showModal).toHaveBeenCalledOnce();
    expect(dialog.textContent).toContain('перевищить кількість робочих місць');
    http.expectNone('/api/admin/appointments/order-1/resume');
  });

  it('schedules a future pause without releasing the workplace in advance', () => {
    const fixture = create({ ...base, status: 'InProgress', repairPlan: { ...plan, forecastFinishUtc: '2026-12-24T22:00:00Z', forecastCalendarDatesOnly: true }, suggestedRemainingWorkDays: 8 });
    const component = fixture.componentInstance; vi.spyOn(component, 'today', 'get').mockReturnValue('2026-12-18');
    component.openPause(); component.pauseForm.patchValue({ reason: 'Деталі', start: '2026-12-21', expectedReturn: '2026-12-25', workplaceReleased: true });
    component.pauseStartChanged();
    expect(component.pauseForm.controls.remainingWorkDays.value).toBe(5);
    component.pauseRepair(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/pause');
    expect(request.request.body).toMatchObject({ start: '2026-12-21', expectedReturn: '2026-12-25', remainingWorkDays: 5, workplaceReleased: false });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'InProgress', repairPlan: plan });
  });

  it('proposes remaining work and preserves the pause draft on conflict', () => {
    const fixture = create({ ...base, status: 'InProgress', repairPlan: { ...plan, forecastFinishUtc: '2026-12-19T22:00:00Z', forecastCalendarDatesOnly: true }, suggestedRemainingWorkDays: 2 });
    const component = fixture.componentInstance; vi.spyOn(component, 'today', 'get').mockReturnValue('2026-12-18');
    component.openPause(); component.pauseForm.patchValue({ reason: 'Запчастина', expectedReturn: '2026-12-20', workplaceReleased: true }); fixture.detectChanges();
    expect((fixture.nativeElement.querySelector('#pause-remaining') as HTMLInputElement).value).toBe('2');
    expect(fixture.nativeElement.querySelector('#pause-heading').parentElement.textContent).toContain('21.12.2026');
    component.pauseForm.controls.remainingWorkDays.setValue(1);
    expect(component.pauseFinish()).toBe('2026-12-20');
    component.pauseForm.controls.remainingWorkDays.setValue(2);
    component.pauseRepair(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/pause');
    expect(request.request.body).toEqual({ version: 41, reason: 'Запчастина', start: '2026-12-18', expectedReturn: '2026-12-20', remainingWorkDays: 2, workplaceReleased: true });
    request.flush(null, { status: 409, statusText: 'Conflict' });
    http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'InProgress', repairPlan: plan, version: 42 }); fixture.detectChanges();
    expect(component.editingPause()).toBe(true);
    expect(component.pauseForm.getRawValue()).toMatchObject({ reason: 'Запчастина', remainingWorkDays: 2, expectedReturn: '2026-12-20' });
  });

  it('requires a new remaining-work estimate for an overdue repair', () => {
    const fixture = create({ ...base, status: 'InProgress', repairPlan: plan, suggestedRemainingWorkDays: null });
    const component = fixture.componentInstance; vi.spyOn(component, 'today', 'get').mockReturnValue('2026-12-18');
    component.openPause(); component.pauseForm.patchValue({ reason: 'Причина', expectedReturn: '2026-12-20' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Вкажіть нову оцінку');
    component.pauseRepair(); http.expectNone('/api/auth/antiforgery');
    expect(component.actionError()).toContain('залишок роботи');
  });

  it('changes the return date in the active pause and preserves the delay action', () => {
    vi.useFakeTimers(); vi.setSystemTime(new Date('2026-12-21T10:00:00Z'));
    const pause = { id: 'pause-1', reason: 'Запчастина', durationDays: 2, workplaceReleased: false, startedOn: '2026-12-18', expectedReturn: '2026-12-20', remainingWorkDays: 2 };
    const paused = { ...base, status: 'Paused' as const, repairPlan: { ...plan, forecastFinishUtc: '2026-12-21T22:00:00Z', forecastCalendarDatesOnly: true }, activePause: pause };
    const fixture = create(paused); const component = fixture.componentInstance; fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#pause-details').parentElement.textContent).toContain('дата відновлення минула');
    expect(fixture.nativeElement.querySelector('#delay-heading')).not.toBeNull();
    component.openPauseReturn(); component.pauseReturn.setValue('2026-12-24'); fixture.detectChanges();
    fixture.nativeElement.querySelector('#pause-return-change').closest('form').dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); token();
    const request = http.expectOne('/api/admin/appointments/order-1/pause/expected-return');
    expect(request.request.method).toBe('PUT'); expect(request.request.body).toEqual({ version: 41, expectedReturn: '2026-12-24' });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...paused, activePause: { ...pause, expectedReturn: '2026-12-24' }, version: 42 });
  });

  it('requires a feasible forecast when resuming late and sends it with the current version', () => {
    vi.useFakeTimers(); vi.setSystemTime(new Date('2026-12-22T10:00:00Z'));
    const pause = { id: 'pause-1', reason: 'Запчастина', durationDays: 2, workplaceReleased: false, startedOn: '2026-12-18', expectedReturn: '2026-12-20', remainingWorkDays: 2 };
    const fixture = create({ ...base, status: 'Paused', repairPlan: { ...plan, forecastFinishUtc: '2026-12-21T22:00:00Z', forecastCalendarDatesOnly: true }, activePause: pause });
    const component = fixture.componentInstance; fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#resume-finish')).not.toBeNull();
    component.requestAdvance(); expect(component.actionError()).toContain('23.12.2026'); http.expectNone('/api/auth/antiforgery');
    component.resumeFinish.setValue('2026-12-23');
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="detail-transition-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); component.requestAdvance(); component.confirmAdvance(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/resume');
    expect(request.request.body).toEqual({ version: 41, forecastFinish: '2026-12-23' });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'InProgress', repairPlan: plan, version: 42 });
  });

  it('previews a chosen full period and requires fresh customer agreement after a conflict', () => {
    const scheduled = { ...base, status: 'Scheduled' as const, repairPlan: plan, dateConflict: true, alternativeStart: '2026-12-20' };
    const fixture = create(scheduled); const component = fixture.componentInstance;
    component.openRepairReschedule();
    const original = { appointmentId: 'order-1', version: 41, agreedStart: '2026-12-18', agreedFinish: '2026-12-20', durationDays: 3, alternativeStart: '2026-12-20', selectedStart: null, selectedFinish: null, fits: false };
    http.expectOne('/api/admin/repair-planning/order-1/reschedule-preview').flush(original); fixture.detectChanges();
    expect(component.repairMoveForm.controls.start.value).toBe('2026-12-20');
    expect(fixture.nativeElement.textContent).toContain('не бронює місце');
    component.repairMoveForm.controls.start.setValue('2026-12-23');
    component.loadRepairMovePreview();
    const preview = http.expectOne(r => r.url.endsWith('/reschedule-preview') && r.params.get('start') === '2026-12-23');
    preview.flush({ ...original, selectedStart: '2026-12-23', selectedFinish: '2026-12-25', fits: true });
    component.saveRepairReschedule(); expect(component.repairMoveError()).toContain('згоду клієнта'); http.expectNone('/api/auth/antiforgery');
    component.repairMoveForm.controls.customerAgreed.setValue(true); component.saveRepairReschedule(); token();
    const request = http.expectOne('/api/admin/repair-planning/order-1/reschedule');
    expect(request.request.body).toEqual({ version: 41, start: '2026-12-23', customerAgreed: true });
    request.flush(null, { status: 409, statusText: 'Conflict' });
    http.expectOne('/api/appointments/order-1').flush({ ...scheduled, version: 42, alternativeStart: '2026-12-26' }); fixture.detectChanges();
    expect(component.repairMoveForm.controls.start.value).toBe('2026-12-23');
    expect(component.repairMoveForm.controls.customerAgreed.value).toBe(false);
    expect(component.repairMovePreview()).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('26.12.2026');
  });

  it('removes a resolved conflict after refreshing without changing the agreed plan', () => {
    const scheduled = { ...base, status: 'Scheduled' as const, repairPlan: plan, dateConflict: true, alternativeStart: '2026-12-20' };
    const fixture = create(scheduled); const component = fixture.componentInstance;
    component.openRepairReschedule();
    http.expectOne('/api/admin/repair-planning/order-1/reschedule-preview').flush(null, { status: 409, statusText: 'Conflict' });
    http.expectOne('/api/appointments/order-1').flush({ ...scheduled, dateConflict: false, alternativeStart: null }); fixture.detectChanges();
    expect(component.editingRepairConflict()).toBe(false);
    expect(fixture.nativeElement.querySelector('.date-conflict')).toBeNull();
    expect(component.item()?.repairPlan?.plannedStartUtc).toBe(plan.plannedStartUtc);
  });

  it('shows actual repair dates independently and marks legacy facts unknown', () => {
    const fixture = create({ ...base, status: 'Completed', repairPlan: plan, actualRepairStartedOn: null, actualRepairFinishedOn: '2026-12-20' });
    const section = fixture.nativeElement.querySelector('section[aria-labelledby="plan-heading"]') as HTMLElement;
    expect(section.textContent).toContain('Фактичний початок'); expect(section.textContent).toContain('Дата невідома');
    expect(section.textContent).toContain('Фактичне завершення'); expect(section.textContent).toContain('20.12.2026');
  });

  it('keeps the overview above tabs and preserves the existing contact and history blocks', () => {
    const fixture = create({ ...base, status: 'InProgress', repairPlan: plan });
    const root = fixture.nativeElement as HTMLElement;
    const tabs = root.querySelector('[role="tablist"]')!;
    expect(root.querySelector('section[aria-labelledby="customer-heading"]')!.compareDocumentPosition(tabs) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(Array.from(root.querySelectorAll('[role="tab"]')).map(tab => tab.textContent?.trim())).toEqual(['Дії', 'Ручний зв’язок', 'Історія']);
    const actions = root.querySelector('#detail-panel-actions')!;
    expect(Array.from(actions.querySelectorAll('section[aria-labelledby=plan-heading] dl dt')).map(el => el.textContent?.trim())).toEqual(['Плановий початок', 'Орієнтовне завершення', 'Фактичний початок', 'Вартість']);
    expect(Array.from(actions.querySelectorAll('section > h2, section > .section-heading h2')).map(h => h.id)).toEqual(['next-heading', 'plan-heading', 'delay-heading', 'pause-heading', 'correction-heading']);
    expect((root.querySelector('#detail-panel-contact') as HTMLElement).hidden).toBe(true);
    expect(root.querySelector('#detail-panel-contact #contact-heading')).not.toBeNull();
    expect(root.querySelector('#detail-panel-history #assignments-heading')).not.toBeNull();
    expect(root.querySelector('#detail-panel-history #history-heading')).not.toBeNull();
  });

  it('preserves the open repair form and entered values when switching tabs', () => {
    const fixture = create({ ...base, status: 'InProgress', repairPlan: plan });
    const component = fixture.componentInstance; component.editPlan(); component.planForm.controls.price.setValue('4321'); fixture.detectChanges();
    component.selectTab('history'); fixture.detectChanges();
    expect((fixture.nativeElement.querySelector('#detail-panel-actions') as HTMLElement).hidden).toBe(true);
    component.selectTab('actions'); fixture.detectChanges();
    expect((fixture.nativeElement.querySelector('#plan-price') as HTMLInputElement).value).toBe('4321');
  });

  it('edits guest contacts while registered orders never send account contact fields', () => {
    const guest = create({ ...base, isGuest: true }); guest.componentInstance.editDetails(); guest.detectChanges();
    expect(guest.nativeElement.querySelector('#detail-customer-name')).not.toBeNull();
    guest.componentInstance.detailsForm.patchValue({ vin: '1hgcm82633a123456', customerName: 'Інше ім’я', customerPhone: '0501234567' });
    guest.componentInstance.saveDetails(); token();
    const guestRequest = http.expectOne('/api/admin/appointments/order-1/details');
    expect(guestRequest.request.body).toMatchObject({ vin: '1HGCM82633A123456', customerName: 'Інше ім’я', customerPhone: '0501234567' });
    guestRequest.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, isGuest: true, version: 42 });
    guest.destroy();
    const registered = create({ ...base, isGuest: false }); registered.componentInstance.editDetails(); registered.detectChanges();
    expect(registered.nativeElement.querySelector('#detail-customer-name')).toBeNull();
    expect(registered.nativeElement.querySelector('#detail-customer-phone')).toBeNull();
    registered.componentInstance.saveDetails(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/details');
    expect(request.request.body).not.toHaveProperty('customerName'); expect(request.request.body).not.toHaveProperty('customerPhone');
    expect(request.request.body).not.toHaveProperty('inspectionStartUtc');
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, version: 42 });
  });

  it('schedules the agreed plan with one confirmation and the exact price', () => {
    vi.useFakeTimers();
    const fixture = create(); const component = fixture.componentInstance; component.editPlan();
    vi.advanceTimersByTime(200);
    const preview = http.expectOne(r => r.url === '/api/admin/repair-capacity/preview');
    const start = preview.request.params.get('start')!;
    preview.flush({ today: start, latestStart: '2099-01-01', nearestStart: start, finish: '2099-01-02', fits: true });
    component.scheduleForm.patchValue({ price: '9007199254740993.01', inspectionPerformed: true, registrationNumber: 'TEST-42' });
    vi.advanceTimersByTime(200);
    http.expectNone(r => r.url === '/api/admin/repair-capacity/preview');
    component.schedule(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/schedule');
    expect(request.request.body).toContain('"price":9007199254740993.01');
    expect(JSON.parse(request.request.body)).toMatchObject({ version: 41, start, durationDays: 1, inspectionPerformed: true, registrationNumber: 'TEST-42' });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'Scheduled', version: 42, repairPlan: plan });
    http.expectNone('/api/admin/appointments/order-1/transition');
  });

  it('schedules an already inspected order without asking for inspection confirmation again', () => {
    vi.useFakeTimers();
    const fixture = create({ ...base, inspectionPerformed: true, inspectionPerformedOn: '2026-01-02' });
    const component = fixture.componentInstance; component.editPlan(); fixture.detectChanges();
    vi.advanceTimersByTime(200);
    const preview = http.expectOne(r => r.url === '/api/admin/repair-capacity/preview');
    const start = preview.request.params.get('start')!;
    preview.flush({ today: start, latestStart: '2099-01-01', nearestStart: start, finish: '2099-01-02', fits: true });
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#schedule-inspection-date')).toBeNull();
    expect(fixture.nativeElement.querySelector('input[formcontrolname="inspectionPerformed"]')).toBeNull();
    component.scheduleForm.patchValue({ price: '100' });
    component.schedule(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/schedule');
    expect(JSON.parse(request.request.body)).toMatchObject({ version: 41, inspectionPerformed: false, price: 100 });
    expect(JSON.parse(request.request.body)).not.toHaveProperty('inspectionPerformedOn');
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, inspectionPerformed: true, inspectionPerformedOn: '2026-01-02', status: 'Scheduled', version: 42, repairPlan: plan });
  });

  it('offers available slots and submits a versioned inspection reschedule', () => {
    const fixture = create({ ...base, needsReschedule: true });
    const component = fixture.componentInstance; component.openReschedule(); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Потребує перенесення');
    const slots = http.expectOne(r => r.url === '/api/inspection-slots');
    const selected = '2099-01-01T10:00:00Z';
    slots.flush({ date: component.rescheduleForm.controls.date.value, slots: [{ startUtc: selected, endUtc: '2099-01-01T10:30:00Z' }] });
    component.rescheduleForm.controls.slot.setValue(selected); fixture.detectChanges();
    component.saveReschedule(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/reschedule-inspection');
    expect(request.request.body).toEqual({ version: 41, inspectionStartUtc: selected });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, version: 42, inspectionStartUtc: selected, needsReschedule: false });
    fixture.detectChanges(); expect(component.rescheduling()).toBe(false);
  });

  it('does not offer rescheduling after an inspection', () => {
    const fixture = create({ ...base, inspectionPerformed: true });
    fixture.componentInstance.openReschedule(); fixture.detectChanges();
    expect(fixture.componentInstance.rescheduling()).toBe(false);
    expect(fixture.nativeElement.querySelector('#reschedule-date')).toBeNull();
    http.expectNone(r => r.url === '/api/inspection-slots');
  });

  it('refuses a stale board action while displaying the current order', () => {
    snapshot.queryParamMap = convertToParamMap({ action: 'plan', version: '40' });
    const fixture = create();
    expect(fixture.componentInstance.conflict()).toBe(true);
    expect(fixture.componentInstance.editingPlan()).toBe(false);
    expect(fixture.componentInstance.item()?.version).toBe(41);
    http.expectNone('/api/auth/antiforgery');
  });

  it('opens the cost and dates form from a board action', () => {
    snapshot.queryParamMap = convertToParamMap({ action: 'edit-plan', version: '41' });
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan });
    expect(fixture.componentInstance.editingPlan()).toBe(true);
    expect(fixture.nativeElement.querySelector('#plan-price')).not.toBeNull();
  });

  it('opens the stage correction form from a board action', () => {
    snapshot.queryParamMap = convertToParamMap({ action: 'correct', version: '41' });
    const fixture = create({ ...base, status: 'InProgress', repairPlan: plan, history: [
      ...base.history, { fromStatus: 'Scheduled', toStatus: 'InProgress', changedAtUtc: '2026-01-02T10:00:00Z', actorName: 'Тест', reason: null },
    ] });
    expect(fixture.componentInstance.correcting()).toBe(true);
    expect(fixture.nativeElement.querySelector('#correction-heading').textContent).toContain('Виправити етап');
    expect(fixture.nativeElement.querySelector('#correction-target')).not.toBeNull();
  });

  it('renders active and historical assignments with actor names, timestamps and legacy unknown release actor', () => {
    const fixture = create({ ...base, assignments: [
      { id: 'a', employeeId: 'one', name: 'Працівник', specialization: 'Маляр', assignedById: 'admin', assignedByName: 'Адміністратор', assignedAtUtc: '2026-01-01T10:00:00Z', releasedAtUtc: null, releasedById: null, releasedByName: null },
      { id: 'b', employeeId: 'two', name: 'Історичний', specialization: 'Майстер', assignedById: 'admin', assignedByName: 'Адміністратор', assignedAtUtc: '2026-01-01T10:00:00Z', releasedAtUtc: '2026-01-01T12:00:00Z', releasedById: null, releasedByName: null },
    ] });
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Призначення працівників'); expect(text).toContain('Активне'); expect(text).toContain('Завершено');
    expect(text).toContain('Призначив(ла): Адміністратор'); expect(text).toContain('Завершив(ла): не зафіксовано');
    expect(text).toContain('Історичний'); expect(text).toContain('01.01.2026 12:00');
  });
  it('renders the administrative details, complete history and offset without inventing assignments', () => {
    const fixture = create({ ...base, status: 'Completed', repairPlan: plan,
      history: [{ fromStatus: 'InProgress', toStatus: 'Cancelled', changedAtUtc: '2026-10-25T01:30:00Z', actorName: 'Адміністратор', reason: 'Причина' }],
      manualContacts: [{ reason: 'Agreement', actorName: 'Оператор', recordedAtUtc: '2026-10-25T00:30:00Z' }],
      paymentConfirmation: { actorName: 'Адміністратор', paidAtUtc: '2026-10-25T01:30:00Z', handedOverAtUtc: '2026-10-25T01:30:00Z' } });
    const text = fixture.nativeElement.textContent as string;
    for (const part of ['Клієнт', '+380000000001', '1HGCM82633A123456', 'Пошкоджено двері', 'UTC+03:00', 'UTC+02:00', 'Адміністратор', 'Причина', 'Оператор', '₴', 'Оплата та видача']) expect(text).toContain(part);
    expect(text).toContain('Історія призначень недоступна');
    expect(fixture.nativeElement.querySelector('summary')).toBeNull();
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
  });

  it.each(['Completed', 'Cancelled'] as const)('keeps contact history read-only for %s', status => {
    const fixture = create({ ...base, status, manualContacts: [{ reason: 'Agreement', actorName: 'Оператор', recordedAtUtc: '2026-01-01T10:00:00Z' }] });
    expect(fixture.nativeElement.textContent).toContain('Оператор');
    expect(fixture.nativeElement.querySelector('#contact-reason')).toBeNull();
    fixture.componentInstance.markContact();
    http.expectNone('/api/auth/antiforgery');
  });

  it('saves changed calendar dates at Kyiv midnight without a time field', () => {
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan }); const component = fixture.componentInstance;
    component.editPlan(); fixture.detectChanges();
    expect((fixture.nativeElement.querySelector('#plan-start') as HTMLInputElement).type).toBe('date');
    component.planForm.patchValue({ start: '2026-07-01', finish: '2026-07-03' });
    component.customerAgreed.setValue(true); component.savePlan(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/repair-plan');
    expect(JSON.parse(request.request.body)).toMatchObject({ version: 41, plannedStartUtc: '2026-06-30T21:00:00.000Z', estimatedFinishUtc: '2026-07-02T21:00:00.000Z', calendarDatesOnly: true, customerAgreed: true });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'Scheduled', repairPlan: plan });
  });

  it('rejects a finish date before the start date', () => {
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan }); const component = fixture.componentInstance;
    component.editPlan(); component.planForm.patchValue({ start: '2026-07-03', finish: '2026-07-01' });
    component.savePlan(); expect(component.planError()).toContain('завершення не може бути раніше'); http.expectNone('/api/auth/antiforgery');
  });

  it('requires the administrator to confirm agreement before changing scheduled dates', () => {
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan }); const component = fixture.componentInstance;
    component.editPlan(); component.planForm.patchValue({ price: '100', start: '2026-07-01', finish: '2026-07-02' }); component.priceReason.setValue('Причина');
    component.savePlan(); expect(component.planError()).toContain('погоджено з клієнтом');
    http.expectNone('/api/auth/antiforgery');
  });

  it('requires a customer-visible reason only when the repair price changes', () => {
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan }); const component = fixture.componentInstance;
    component.editPlan(); component.planForm.controls.price.setValue('1500'); component.savePlan();
    expect(component.planError()).toContain('причину зміни вартості'); http.expectNone('/api/auth/antiforgery');
    component.priceReason.setValue('Додаткові роботи'); component.savePlan(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/repair-plan');
    expect(JSON.parse(request.request.body).priceReason).toBe('Додаткові роботи');
    expect(JSON.parse(request.request.body)).not.toHaveProperty('customerAgreed');
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'Scheduled', repairPlan: plan });
  });

  it('explains report consequences and confirms a status correction with its reason', () => {
    const fixture = create({ ...base, status: 'Completed', repairPlan: plan,
      history: [{ fromStatus: 'AwaitingPayment', toStatus: 'Completed', changedAtUtc: '2026-01-01T10:00:00Z', actorName: 'Адміністратор', reason: null }] });
    const component = fixture.componentInstance; component.openCorrection(); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('виключені зі звіту');
    expect(fixture.nativeElement.textContent).toContain('не повертає і не отримує кошти');
    component.correctionForm.controls.reason.setValue('Помилковий статус');
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="correction-confirm-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); component.requestCorrection(); expect(dialog.showModal).toHaveBeenCalledOnce();
    http.expectNone('/api/auth/antiforgery'); component.confirmCorrection(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/correct-status');
    expect(request.request.body).toEqual({ version: 41, target: 'AwaitingPayment', reason: 'Помилковий статус', confirmed: true });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'AwaitingPayment', repairPlan: plan });
  });

  it('keeps the restoration reason and refreshes available slots after a conflict', () => {
    const cancelled: AdminAppointment = { ...base, status: 'Cancelled', inspectionStartUtc: '2020-01-01T10:00:00Z', history: [
      { fromStatus: 'AwaitingInspection', toStatus: 'Cancelled', changedAtUtc: '2026-01-01T10:00:00Z', actorName: 'Адміністратор', reason: 'Помилка' },
    ] };
    const fixture = create(cancelled), component = fixture.componentInstance; component.openCorrection(); fixture.detectChanges();
    component.correctionForm.patchValue({ date: component.today, reason: 'Відновити', slot: '2026-11-22T07:00:00Z' });
    component.confirmCorrection(); token();
    http.expectOne('/api/admin/appointments/order-1/correct-status').flush(null, { status: 409, statusText: 'Conflict' });
    http.expectOne('/api/appointments/order-1').flush(cancelled);
    http.expectOne(r => r.url === '/api/inspection-slots' && r.params.get('date') === component.today).flush({ slots: [] }); fixture.detectChanges();
    expect(component.correcting()).toBe(true); expect(component.correctionForm.controls.reason.value).toBe('Відновити');
    expect(fixture.nativeElement.textContent).toContain('вільного часу немає');
  });

  it('restores an inspected order without choosing a new inspection slot', () => {
    const cancelled: AdminAppointment = { ...base, status: 'Cancelled', inspectionPerformed: true, inspectionPerformedOn: '2026-01-01', history: [
      { fromStatus: 'AwaitingInspection', toStatus: 'Cancelled', changedAtUtc: '2026-01-02T10:00:00Z', actorName: 'Адміністратор', reason: 'Помилка' },
    ] };
    const fixture = create(cancelled), component = fixture.componentInstance;
    component.openCorrection(); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#restore-date')).toBeNull();
    expect(fixture.nativeElement.querySelector('#correction-target').textContent).toContain('Очікує погодження');
    http.expectNone(r => r.url === '/api/inspection-slots');
    component.correctionForm.controls.reason.setValue('Помилка');
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="correction-confirm-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); component.requestCorrection(); expect(dialog.showModal).toHaveBeenCalledOnce();
    component.confirmCorrection(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/correct-status');
    expect(request.request.body).toEqual({ version: 41, target: 'AwaitingInspection', reason: 'Помилка', confirmed: true });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...cancelled, status: 'AwaitingInspection' });
  });

  it('allows agreeing revised dates before restoring a cancelled planned repair', () => {
    const cancelled: AdminAppointment = { ...base, status: 'Cancelled', inspectionPerformed: true, repairPlan: plan, history: [
      { fromStatus: 'Scheduled', toStatus: 'Cancelled', changedAtUtc: '2026-01-02T10:00:00Z', actorName: 'Адміністратор', reason: 'Помилка' },
    ] };
    const fixture = create(cancelled), component = fixture.componentInstance;
    component.openCorrection(); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#restore-date')).toBeNull();
    component.editPlan(); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#plan-start')).not.toBeNull();
    component.planForm.patchValue({ start: '2027-01-25', finish: '2027-01-27' });
    component.savePlan(); expect(component.planError()).toContain('погоджено з клієнтом');
    component.customerAgreed.setValue(true); component.savePlan(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/repair-plan');
    expect(JSON.parse(request.request.body).customerAgreed).toBe(true);
    request.flush(null); http.expectOne('/api/appointments/order-1').flush(cancelled);
  });

  it('keeps revised dates visible after a cancelled repair plan conflicts', () => {
    const cancelled: AdminAppointment = { ...base, status: 'Cancelled', inspectionPerformed: true, repairPlan: plan, history: [
      { fromStatus: 'Scheduled', toStatus: 'Cancelled', changedAtUtc: '2026-01-02T10:00:00Z', actorName: 'Адміністратор', reason: 'Помилка' },
    ] };
    const fixture = create(cancelled), component = fixture.componentInstance;
    component.editPlan(); component.planForm.patchValue({ start: '2027-01-25', finish: '2027-01-27' });
    component.customerAgreed.setValue(true); component.savePlan(); token();
    http.expectOne('/api/admin/appointments/order-1/repair-plan').flush(null, { status: 409, statusText: 'Conflict' });
    http.expectOne('/api/appointments/order-1').flush({ ...cancelled, version: 42 }); fixture.detectChanges();
    expect(component.editingPlan()).toBe(true);
    expect(component.planForm.controls.start.value).toBe('2027-01-25');
    expect(fixture.nativeElement.querySelector('#plan-start')).not.toBeNull();
  });

  it('preserves original fractional timestamps when changing only the price', () => {
    const precise = { ...plan, plannedStartUtc: '2026-07-01T09:00:00.123Z', estimatedFinishUtc: '2026-07-02T09:00:00.456Z' };
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: precise }); const component = fixture.componentInstance;
    component.editPlan(); component.planForm.controls.price.setValue('200'); component.priceReason.setValue('Додаткові роботи'); component.savePlan(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/repair-plan');
    expect(JSON.parse(request.request.body)).toMatchObject({ plannedStartUtc: precise.plannedStartUtc, estimatedFinishUtc: precise.estimatedFinishUtc });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'Scheduled', repairPlan: precise });
  });

  it('asks for confirmation before a direct status transition and ignores cancellation', () => {
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan, registrationNumber: 'TEST-42' }); const component = fixture.componentInstance;
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="detail-transition-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); component.requestAdvance(); expect(dialog.showModal).toHaveBeenCalledOnce();
    http.expectNone('/api/auth/antiforgery'); component.pendingTransition.set(null);
    expect(component.item()?.status).toBe('Scheduled'); http.expectNone('/api/admin/appointments/order-1/transition');
    component.requestAdvance(); component.confirmAdvance(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/transition');
    expect(request.request.body).toMatchObject({ target: 'InProgress', version: 41 });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'InProgress', repairPlan: plan, version: 42 });
  });

  it('requires a number before starting and sends it with the displayed version', () => {
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan, registrationNumber: null });
    const component = fixture.componentInstance;
    component.requestAdvance();
    expect(component.actionError()).toContain('Вкажіть номер автомобіля');
    http.expectNone('/api/auth/antiforgery');
    component.transitionForm.controls.registrationNumber.setValue(' TEST-Ä 42 ');
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="detail-transition-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); component.requestAdvance(); component.confirmAdvance(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/transition');
    expect(request.request.body).toMatchObject({ version: 41, target: 'InProgress', registrationNumber: 'TEST-Ä 42' });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'InProgress', repairPlan: plan, registrationNumber: 'TEST-Ä 42', version: 42 });
  });

  it('sends a number correction with the order version', () => {
    const fixture = create({ ...base, registrationNumber: 'OLD' }); const component = fixture.componentInstance;
    component.editRegistration(); component.registrationNumber.setValue(' NEW-42 '); component.saveRegistration(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/registration-number');
    expect(request.request.body).toEqual({ version: 41, registrationNumber: 'NEW-42' });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, registrationNumber: 'NEW-42', version: 42 });
  });

  it.each([
    { status: 'InProgress' as const, previous: null, value: ' ZZ-42 ', expected: 'ZZ-42' },
    { status: 'Paused' as const, previous: 'OLD-42', value: ' TEST-Ä 42 ', expected: 'TEST-Ä 42' },
  ])('submits the visible registration form for $status', ({ status, previous, value, expected }) => {
    const fixture = create({ ...base, status, registrationNumber: previous });
    const open = Array.from(fixture.nativeElement.querySelectorAll('section[aria-labelledby="customer-heading"] button') as NodeListOf<HTMLButtonElement>)
      .find(button => button.textContent?.includes('Редагувати дані'))!;
    open.click(); fixture.detectChanges();
    const input = fixture.nativeElement.querySelector('#detail-registration') as HTMLInputElement;
    input.value = value; input.dispatchEvent(new Event('input', { bubbles: true }));
    input.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    token();
    const request = http.expectOne('/api/admin/appointments/order-1/details');
    expect(request.request.body).toMatchObject({ version: 41, registrationNumber: expected, make: base.make, model: base.model });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status, registrationNumber: expected, version: 42 });
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('section[aria-labelledby="customer-heading"]').textContent).toContain(expected);
  });

  it('retains a registration draft and shows a local conflict before retrying with the latest version', () => {
    const fixture = create({ ...base, status: 'InProgress', registrationNumber: 'OLD' });
    fixture.componentInstance.editDetails(); fixture.detectChanges();
    const input = fixture.nativeElement.querySelector('#detail-registration') as HTMLInputElement;
    input.value = 'NEW-42'; input.dispatchEvent(new Event('input', { bubbles: true }));
    input.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); token();
    http.expectOne('/api/admin/appointments/order-1/details').flush(null, { status: 409, statusText: 'Conflict' });
    http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'InProgress', registrationNumber: 'OTHER', version: 42 });
    fixture.detectChanges();
    const restored = fixture.nativeElement.querySelector('#detail-registration') as HTMLInputElement;
    expect(restored.value).toBe('NEW-42');
    expect(restored.closest('form')!.querySelector('[role="alert"]')!.textContent).toContain('Замовлення змінилося');
    restored.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); token();
    const retry = http.expectOne('/api/admin/appointments/order-1/details');
    expect(retry.request.body).toMatchObject({ version: 42, registrationNumber: 'NEW-42' });
    retry.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'InProgress', registrationNumber: 'NEW-42', version: 43 });
  });

  it('shows a failed registration save beside the editor without losing the entered number', () => {
    const fixture = create({ ...base, status: 'InProgress', registrationNumber: null });
    fixture.componentInstance.editDetails(); fixture.detectChanges();
    const input = fixture.nativeElement.querySelector('#detail-registration') as HTMLInputElement;
    input.value = 'TEST-42'; input.dispatchEvent(new Event('input', { bubbles: true }));
    input.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); token();
    http.expectOne('/api/admin/appointments/order-1/details').flush(null, { status: 500, statusText: 'Error' });
    fixture.detectChanges();
    expect(input.value).toBe('TEST-42');
    expect(input.closest('form')!.querySelector('[role="alert"]')!.textContent).toContain('Не вдалося виконати дію');
  });

  it('keeps the VIN draft when the save endpoint returns 404 but the order still exists', () => {
    const fixture = create({ ...base, vin: null });
    fixture.componentInstance.editDetails(); fixture.detectChanges();
    const input = fixture.nativeElement.querySelector('#detail-vin') as HTMLInputElement;
    input.value = '1HGCM82633A123456'; input.dispatchEvent(new Event('input', { bubbles: true }));
    input.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); token();
    http.expectOne('/api/admin/appointments/order-1/details').flush(null, { status: 404, statusText: 'Not Found' });
    http.expectOne('/api/appointments/order-1').flush({ ...base, vin: null });
    fixture.detectChanges();
    const restored = fixture.nativeElement.querySelector('#detail-vin') as HTMLInputElement;
    expect(restored.value).toBe('1HGCM82633A123456');
    expect(restored.closest('form')!.querySelector('[role="alert"]')!.textContent).toContain('Не вдалося виконати дію');
    expect(fixture.componentInstance.error()).toBeNull();
    restored.closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); token();
    const retry = http.expectOne('/api/admin/appointments/order-1/details');
    expect(retry.request.body.vin).toBe('1HGCM82633A123456');
    retry.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, version: 42 });
    fixture.detectChanges();
    expect(fixture.componentInstance.item()?.vin).toBe('1HGCM82633A123456');
  });

  it('shows the missing order page when the order reload also returns 404', () => {
    const fixture = create();
    fixture.componentInstance.editDetails(); fixture.componentInstance.saveDetails(); token();
    http.expectOne('/api/admin/appointments/order-1/details').flush(null, { status: 404, statusText: 'Not Found' });
    http.expectOne('/api/appointments/order-1').flush(null, { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();
    expect(fixture.componentInstance.error()).toBe('missing');
    expect(fixture.nativeElement.textContent).toContain('Замовлення не знайдено');
  });

  it('sends the exact decimal literal and rejects values outside decimal precision', () => {
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan }); const component = fixture.componentInstance;
    component.editPlan();
    component.planForm.setValue({ price: '9007199254740993,01', start: '2026-10-25', startOffset: '+03:00', finish: '2026-10-25', finishOffset: '+02:00', inspectionPerformed: true });
    component.priceReason.setValue('Додаткові роботи');
    component.savePlan(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/repair-plan');
    expect(request.request.body).toContain('"price":9007199254740993.01');
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'Scheduled', repairPlan: { ...plan, agreedPriceExact: '9007199254740993.01' }, version: 42 }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('9 007 199 254 740 993,01 ₴');
    component.editPlan();
    expect(component.planForm.controls.price.value).toBe('9007199254740993.01');
    component.planForm.controls.price.setValue('0.12345678901234567890123456789');
    component.savePlan(); expect(component.planError()).toContain('точно зберегти'); http.expectNone('/api/auth/antiforgery');
  });

  it('uses only the next transition and requires both completion facts', () => {
    const fixture = create({ ...base, status: 'AwaitingPayment', repairPlan: plan }); const component = fixture.componentInstance;
    component.advance(); expect(component.actionError()).toContain('оплату і передачу'); http.expectNone('/api/auth/antiforgery');
    component.transitionForm.controls.paymentReceived.setValue(true); component.advance(); http.expectNone('/api/auth/antiforgery');
    component.transitionForm.controls.vehicleHandedOver.setValue(true); component.advance(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/transition');
    expect(request.request.body).toMatchObject({ version: 41, target: 'Completed', paymentReceived: true, vehicleHandedOver: true });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'Completed', repairPlan: plan, version: 42 }); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
  });

  it('reloads on conflict without replaying the action or overwriting the plan draft', () => {
    const fixture = create({ ...base, status: 'Scheduled', repairPlan: plan }); const component = fixture.componentInstance;
    component.editPlan(); component.planForm.controls.price.setValue('4567'); component.priceReason.setValue('Додаткові роботи'); component.savePlan(); token();
    const pending = http.expectOne('/api/admin/appointments/order-1/repair-plan');
    expect(JSON.parse(pending.request.body).plannedStartUtc).toBe(plan.plannedStartUtc);
    expect(JSON.parse(pending.request.body).estimatedFinishUtc).toBe(plan.estimatedFinishUtc);
    pending.flush(null, { status: 409, statusText: 'Conflict' });
    expect(component.loading()).toBe(true);
    http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'InProgress', repairPlan: plan, version: 42 }); fixture.detectChanges();
    expect(component.planForm.controls.price.value).toBe('4567');
    expect(component.item()?.version).toBe(42);
    expect(fixture.nativeElement.textContent).toContain('завантаження змінилися');
    http.expectNone('/api/admin/appointments/order-1/repair-plan');
  });

  it('requires a reason in the cancellation dialog and does not auto-repeat a stale cancellation', () => {
    const fixture = create(); const component = fixture.componentInstance;
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="cancel-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); dialog.close = vi.fn(); component.openCancel(); expect(dialog.showModal).toHaveBeenCalledOnce();
    component.cancelForm.controls.reason.setValue('   '); component.confirmCancel(); expect(component.cancelError()).toContain('причину'); http.expectNone('/api/auth/antiforgery');
    component.cancelForm.controls.reason.setValue('  Причина  '); component.confirmCancel(); expect(dialog.close).toHaveBeenCalledOnce(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/cancel'); expect(request.request.body).toEqual({ version: 41, confirmed: true, reason: 'Причина' });
    request.flush(null, { status: 409, statusText: 'Conflict' }); http.expectOne('/api/appointments/order-1').flush({ ...base, version: 42 }); fixture.detectChanges();
    expect(component.cancelForm.controls.reason.value).toBe('  Причина  '); http.expectNone('/api/admin/appointments/order-1/cancel');
  });

  it.each(['InProgress', 'Paused'] as const)('terminates %s only after positive price and confirming removal', status => {
    const fixture = create({ ...base, status, repairPlan: plan }); const component = fixture.componentInstance;
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="cancel-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); dialog.close = vi.fn(); component.openCancel();
    component.cancelForm.patchValue({ reason: 'Внутрішній коментар', outcome: 'terminate', amount: '0' }); component.confirmCancel();
    expect(component.cancelError()).toContain('прибрано'); http.expectNone('/api/auth/antiforgery');
    component.cancelForm.controls.workplaceReleased.setValue(true); component.confirmCancel();
    expect(component.cancelError()).toContain('додатну'); http.expectNone('/api/auth/antiforgery');
    component.cancelForm.controls.amount.setValue('3000,00'); component.confirmCancel(); token();
    const request = http.expectOne('/api/admin/appointments/order-1/terminate');
    expect(JSON.parse(request.request.body)).toEqual({ version: 41, price: 3000, reason: 'Внутрішній коментар', workplaceReleased: true });
    request.flush(null, { status: 409, statusText: 'Conflict' });
    http.expectOne('/api/appointments/order-1').flush({ ...base, status, repairPlan: plan, version: 42 }); fixture.detectChanges();
    expect(component.cancelForm.controls.amount.value).toBe('3000,00');
  });

  it('cancels an active repair after confirming no work and removal', () => {
    const fixture = create({ ...base, status: 'InProgress', repairPlan: plan }); const component = fixture.componentInstance;
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="cancel-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); dialog.close = vi.fn(); component.openCancel();
    component.cancelForm.patchValue({ reason: 'Робіт не було', outcome: 'cancel', workplaceReleased: true });
    component.confirmCancel(); token(); const request = http.expectOne('/api/admin/appointments/order-1/cancel');
    expect(request.request.body).toEqual({ version: 41, confirmed: true, reason: 'Робіт не було', workplaceReleased: true });
    request.flush(null); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'Cancelled', repairPlan: plan, version: 42 });
  });

  it('copies contact information and records a separately selected contact reason', async () => {
    const fixture = create(); const writeText = vi.fn().mockResolvedValue(undefined);
    vi.stubGlobal('navigator', { clipboard: { writeText } });
    const component = fixture.componentInstance;
    await component.copyPhone(base.customerPhone); expect(writeText).toHaveBeenCalledWith(base.customerPhone);
    component.contactForm.controls.reason.setValue('ScheduleConflictOrReschedule');
    component.activeTab.set('contact'); fixture.detectChanges();
    const preview = fixture.nativeElement.querySelector('#detail-panel-contact app-contact-message-preview') as HTMLElement;
    const language = preview.querySelector('select')!;
    expect(language.value).toBe('uk');
    language.value = 'ru'; language.dispatchEvent(new Event('change')); fixture.detectChanges();
    preview.querySelector('button')!.click();
    expect(writeText).toHaveBeenLastCalledWith(preview.querySelector('.message')!.textContent);
    expect(writeText.mock.lastCall?.[0]).toContain('Здравствуйте!');
    http.expectNone('/api/auth/antiforgery');
    (fixture.nativeElement.querySelector('dialog[aria-labelledby="manual-contact-title"]') as HTMLDialogElement).showModal = vi.fn();
    (fixture.nativeElement.querySelector('dialog[aria-labelledby="manual-contact-title"]') as HTMLDialogElement).close = vi.fn();
    component.markContact(); http.expectOne('/api/appointments/order-1').flush(base);
    const dialog = fixture.debugElement.query(By.directive(ManualContactDialog)).componentInstance as ManualContactDialog;
    expect(dialog.message()).toBe(component.contactText());
    expect(dialog.language()).toBe('ru');
    dialog.confirm();
    token(); const request = http.expectOne('/api/admin/appointments/order-1/manual-contact');
    expect(request.request.body).toEqual({ reason: 'ScheduleConflictOrReschedule', version: 41, customerPhone: base.customerPhone, customerName: base.customerName }); request.flush(null);
    http.expectOne('/api/appointments/order-1').flush({ ...base, manualContacts: [{ reason: 'ScheduleConflictOrReschedule', actorName: 'Оператор', recordedAtUtc: '2026-01-01T10:00:00Z' }] });
    fixture.detectChanges(); expect(fixture.nativeElement.textContent).toContain('Оператор');
  });
  it('suggests a relevant contact reason and text for an order in progress', () => {
    const fixture = create({ ...base, status: 'InProgress', repairPlan: plan });
    expect(fixture.componentInstance.contactForm.controls.reason.value).toBe('Agreement');
    expect(fixture.componentInstance.contactText()).toContain('Повідомляємо актуальні умови ремонту автомобіля Тест Авто');
  });

  it('handles 403, 404 and an unexpected customer projection safely', () => {
    const fixture = TestBed.createComponent(AppointmentDetailsAdmin); fixture.detectChanges();
    http.expectOne('/api/appointments/order-1').flush(null, { status: 403, statusText: 'Forbidden' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Доступ заборонено');
    fixture.componentInstance.load(); http.expectOne('/api/appointments/order-1').flush(null, { status: 404, statusText: 'Not Found' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Замовлення не знайдено');
    fixture.componentInstance.load(); http.expectOne('/api/appointments/order-1').flush({ id: 'order-1' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Доступ заборонено');
  });

  it('shows a retryable load failure and handles a revoked session during an action', () => {
    const fixture = TestBed.createComponent(AppointmentDetailsAdmin); fixture.detectChanges();
    http.expectOne('/api/appointments/order-1').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити замовлення');
    fixture.componentInstance.load(); http.expectOne('/api/appointments/order-1').flush({ ...base, status: 'Scheduled', repairPlan: plan, registrationNumber: 'TEST-42' }); fixture.detectChanges();
    fixture.componentInstance.advance(); token();
    http.expectOne('/api/admin/appointments/order-1/transition').flush(null, { status: 403, statusText: 'Forbidden' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Доступ заборонено');
    expect(fixture.nativeElement.querySelector('form')).toBeNull();
  });

  it('cancels a stale details read when the route changes', () => {
    const fixture = TestBed.createComponent(AppointmentDetailsAdmin); fixture.detectChanges();
    const old = http.expectOne('/api/appointments/order-1'); params.next(convertToParamMap({ id: 'order-2' }));
    expect(old.cancelled).toBe(true); http.expectOne('/api/appointments/order-2').flush({ ...base, id: 'order-2', model: 'Нове' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Нове');
  });
});
