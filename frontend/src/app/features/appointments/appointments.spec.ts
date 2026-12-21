import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { AppointmentList } from './appointment-list/appointment-list';
import { AppointmentDetail } from './appointment-detail/appointment-detail';
import { CancelAppointment } from './cancel-appointment/cancel-appointment';
import { By } from '@angular/platform-browser';
import { signal } from '@angular/core';

const summary = { id: 'one', make: 'Марка', model: 'Модель', maskedVin: '*************4352', inspectionStartUtc: '2026-07-01T08:00:00Z', status: 'AwaitingInspection', repairPlan: null };
const plan = { agreedPriceExact: '1250.5', currency: 'UAH', plannedStartUtc: '2026-07-01T08:00:00Z', estimatedFinishUtc: '2026-12-01T08:00:00Z' };
const detail = { ...summary, registrationNumber: 'AA 1234 BB', vin: '1HGCM82633A004352', problemDescription: 'Опис проблеми', history: [{ fromStatus: null, toStatus: 'AwaitingInspection', changedAtUtc: '2026-12-01T08:00:00Z', actorName: 'СЕКРЕТ', reason: 'ВНУТРІШНЄ' }], repairPlan: plan, participants: [{ name: 'Майстер', specialization: 'Маляр', assignedAtUtc: 'ВНУТРІШНЄ' }], customerPhone: 'СЕКРЕТ' };

describe('personal appointments pages', () => {
  let http: HttpTestingController;
  const params = new BehaviorSubject(convertToParamMap({ id: 'one' }));
  beforeEach(() => { params.next(convertToParamMap({ id: 'one' })); TestBed.configureTestingModule({ imports: [AppointmentList, AppointmentDetail], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting(), { provide: ActivatedRoute, useValue: { paramMap: params } }] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => http.verify());
  it('loads own records and changes categories with empty and retry states', () => {
    const fixture = TestBed.createComponent(AppointmentList); fixture.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' });
    expect(fixture.nativeElement.textContent).toContain('Завантажуємо записи');
    http.expectOne('/api/appointments/my?category=active').flush([summary]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Марка Модель');
    expect(fixture.nativeElement.textContent).not.toContain('*************4352');
    expect(fixture.nativeElement.textContent).toContain('Очікує огляду');
    expect(fixture.nativeElement.textContent).toContain('11:00');
    const c = fixture.componentInstance;
    c.select('active'); const cancelled = http.expectOne('/api/appointments/my?category=active');
    c.select('completed'); expect(cancelled.cancelled).toBe(true);
    http.expectOne('/api/appointments/my?category=completed').flush([]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Завершених записів поки немає');
    c.select('cancelled'); http.expectOne('/api/appointments/my?category=cancelled').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити записи');
    c.select('cancelled'); http.expectOne('/api/appointments/my?category=cancelled').flush([{ ...summary, status: 'Cancelled', repairPlan: plan }]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Скасовано'); expect(fixture.nativeElement.textContent).not.toContain('Орієнтовна готовність');
  });
  it('shows the information relevant to each order stage, without VIN', () => {
    const fixture = TestBed.createComponent(AppointmentList); fixture.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' });
    const base = { ...summary, registrationNumber: 'AA 1234 BB', pauseExpectedReturn: null };
    http.expectOne('/api/appointments/my?category=active').flush([
      { ...base, id: 'waiting', inspectionStartUtc: '2099-01-01T08:00:00Z' },
      { ...base, id: 'scheduled', status: 'Scheduled', repairPlan: { ...plan, calendarDatesOnly: true } },
      { ...base, id: 'paused', status: 'Paused', repairPlan: plan, pauseExpectedReturn: '2026-12-20' },
      { ...base, id: 'cancelled', status: 'Cancelled', registrationNumber: null },
      { ...base, id: 'complete', status: 'Completed', repairPlan: plan },
      { ...base, id: 'progress', status: 'InProgress', repairPlan: plan },
      { ...base, id: 'payment', status: 'AwaitingPayment', repairPlan: { ...plan, agreedPriceExact: '0' } },
      { ...base, id: 'cancelled-plan', status: 'Cancelled', repairPlan: plan },
      { ...base, id: 'waiting-plan', status: 'AwaitingInspection', repairPlan: plan },
    ]); fixture.detectChanges();
    const cards = Array.from(fixture.nativeElement.querySelectorAll('article.card')) as HTMLElement[];
    expect(cards[0].textContent).toContain('01.01.2099');
    expect(cards[0].textContent).toContain('AA 1234 BB');
    expect(cards[0].textContent).toContain('Скасувати запис');
    expect(cards[1].textContent).toContain('Узгоджена вартість');
    expect(cards[1].textContent).toContain('01.07.2026');
    expect(cards[1].textContent).not.toContain('Час огляду');
    expect(cards[1].textContent).not.toContain('11:00');
    expect(cards[2].textContent).toContain('Орієнтовне відновлення');
    expect(cards[2].textContent).toContain('20.12.2026');
    expect(cards[2].textContent).toContain('Дата невідома');
    expect(cards[3].textContent).not.toContain('Запланований огляд');
    expect(cards[3].querySelector('.vehicle-plate')).toBeNull();
    expect(cards[4].textContent).not.toContain('Скасувати запис');
    expect(cards[5].textContent).toContain('У роботі');
    expect(cards[6].textContent).toContain('Очікує оплати');
    expect(cards[6].textContent).toContain('0,00 ₴');
    expect(cards[7].textContent).not.toContain('Орієнтовна готовність');
    expect(cards[7].textContent).not.toContain('Запланований огляд');
    expect(cards[8].textContent).toContain('Час огляду');
    expect(cards[8].textContent).toContain('Дата огляду');
    expect(cards[8].textContent).toContain('Дати ремонту');
    expect(cards[0].querySelector('.card-vehicle .vehicle-plate')).not.toBeNull();
    expect(cards[0].querySelector('.card-badges .vehicle-plate')).toBeNull();
    expect(cards[2].querySelector('.card-badges .pause-return')?.textContent).toContain('20.12.2026');
    for (const card of cards) {
      expect(card.querySelector('summary')).not.toBeNull();
      expect(card.querySelector('.actions__menu a')?.textContent).toContain('Переглянути');
      expect(card.querySelector('.card-vehicle h2 a')?.getAttribute('href')).toBe(card.querySelector('.actions__menu a')?.getAttribute('href'));
      expect(card.textContent).not.toContain('*************4352');
    }
  });
  it('uses actual dates for work and readiness and never invents legacy facts', () => {
    const fixture = TestBed.createComponent(AppointmentList); fixture.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' });
    const changed = { ...plan, calendarDatesOnly: true, forecastFinishUtc: '2026-12-29T22:00:00Z', forecastCalendarDatesOnly: true };
    http.expectOne('/api/appointments/my?category=active').flush([
      { ...summary, id: 'working', status: 'InProgress', repairPlan: changed, actualRepairStartedOn: '2026-12-19' },
      { ...summary, id: 'ready', status: 'AwaitingPayment', repairPlan: changed, actualRepairStartedOn: '2026-12-19', actualRepairFinishedOn: '2026-12-24', repairTerminated: true },
      { ...summary, id: 'legacy', status: 'Completed', repairPlan: changed },
      { ...summary, id: 'cancelled', status: 'Cancelled', repairPlan: changed },
    ]); fixture.detectChanges();
    const cards = Array.from(fixture.nativeElement.querySelectorAll('article.card')) as HTMLElement[];
    expect(cards[0].textContent).toContain('19.12.2026 — 30.12.2026');
    expect(cards[0].querySelector('dd[aria-label*="Фактичний початок"]')?.getAttribute('aria-label')).toContain('Орієнтовна готовність: 30.12.2026');
    expect(cards[1].textContent).toContain('24.12.2026'); expect(cards[1].textContent).not.toContain('30.12.2026'); expect(cards[1].textContent).toContain('Ремонт припинено');
    expect(cards[2].textContent?.match(/Дата невідома/g)).toHaveLength(2); expect(cards[2].textContent).not.toContain('30.12.2026');
    expect(cards[3].textContent).not.toContain('2026'); expect(cards[3].textContent).toContain('Узгоджена вартість');
  });
  it('shows customer-safe forecast and agreement history with numeric dates', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, status: 'InProgress', repairPlan: { ...plan, forecastFinishUtc: '2026-12-29T22:00:00Z', forecastCalendarDatesOnly: true },
      forecastHistory: [{ previousFinishUtc: '2026-12-24T22:00:00Z', newFinishUtc: '2026-12-29T22:00:00Z', changedAtUtc: '2026-12-20T10:00:00Z', actorName: 'INTERNAL' }],
      repairReschedules: [{ previousStartUtc: '2026-12-20T22:00:00Z', previousFinishUtc: '2026-12-24T22:00:00Z', previousCalendarDatesOnly: true, newStartUtc: '2026-12-21T22:00:00Z', newFinishUtc: '2026-12-25T22:00:00Z', newCalendarDatesOnly: true, changedAtUtc: '2026-12-20T10:00:00Z', actorName: 'INTERNAL' }] }); fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('[aria-labelledby="customer-plan-heading"]')?.textContent).toContain('30.12.2026');
    expect(root.textContent).toContain('25.12.2026 → 30.12.2026'); expect(root.textContent).toContain('21.12.2026');
    expect(root.textContent).not.toContain('INTERNAL'); expect(root.textContent).not.toContain('2026-12-');
  });
  it('shows agreement waiting without repair terms or self-cancellation', () => {
    const fixture = TestBed.createComponent(AppointmentList); fixture.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' });
    http.expectOne('/api/appointments/my?category=active').flush([{ ...summary, inspectionStartUtc: '2099-01-01T08:00:00Z', inspectionPerformed: true, repairPlan: plan }]); fixture.detectChanges();
    const card = fixture.nativeElement.querySelector('article.card') as HTMLElement;
    expect(card.textContent).toContain('Очікує погодження');
    expect(card.textContent).toContain('Огляд проведено. Ремонт ще не заплановано.');
    expect(card.textContent).not.toContain('Орієнтовна готовність');
    expect(card.textContent).not.toContain('Скасувати запис');
  });
  it('shows the same current forecast and separate return date on the list and detail', () => {
    const forecast = { ...plan, calendarDatesOnly: true, estimatedFinishUtc: '2026-12-15T22:00:00Z', forecastFinishUtc: '2026-12-21T22:00:00Z', forecastCalendarDatesOnly: true };
    const list = TestBed.createComponent(AppointmentList); list.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' });
    http.expectOne('/api/appointments/my?category=active').flush([{ ...summary, status: 'Paused', repairPlan: forecast, pauseExpectedReturn: '2026-12-20' }]); list.detectChanges();
    const listText = list.nativeElement.textContent as string;
    expect(listText).toContain('22.12.2026'); expect(listText).toContain('20.12.2026'); expect(listText).not.toContain('16.12.2026');
    list.destroy();
    const details = TestBed.createComponent(AppointmentDetail); details.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, status: 'Paused', repairPlan: forecast, pauseExpectedReturn: '2026-12-20' }); details.detectChanges();
    const section = details.nativeElement.querySelector('[aria-labelledby="customer-plan-heading"]') as HTMLElement;
    expect(section.textContent).toContain('22.12.2026'); expect(section.textContent).toContain('20.12.2026'); expect(section.textContent).not.toContain('16.12.2026');
  });
  it('loads the current service phone on request and supports retry', () => {
    const fixture = TestBed.createComponent(AppointmentList); fixture.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' });
    http.expectOne('/api/appointments/my?category=active').flush([summary]); fixture.detectChanges();
    http.expectNone('/api/public/contacts');
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="service-contact-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn();
    const contactButton = Array.from(fixture.nativeElement.querySelectorAll('.actions__menu button') as NodeListOf<HTMLButtonElement>)
      .find(button => button.textContent?.includes('Зв’язатися з сервісом'))!;
    contactButton.click(); fixture.detectChanges();
    expect(dialog.showModal).toHaveBeenCalledOnce();
    http.expectOne('/api/public/contacts').flush(null, { status: 503, statusText: 'Unavailable' }); fixture.detectChanges();
    expect(dialog.textContent).toContain('Контактні дані тимчасово недоступні');
    dialog.querySelector<HTMLButtonElement>('app-public-contacts button')!.click();
    http.expectOne('/api/public/contacts').flush({ phone: '+380000000000', address: 'Адреса', workingHours: 'Години' }); fixture.detectChanges();
    expect(dialog.querySelector('a')?.getAttribute('href')).toBe('tel:+380000000000');
    expect(dialog.textContent).not.toContain('Адреса');
    fixture.componentInstance.contactClosed(); fixture.detectChanges();
    expect(dialog.querySelector('app-public-contacts')).toBeNull();
  });
  it('refreshes the selected list after cancellation', () => {
    const fixture = TestBed.createComponent(AppointmentList); fixture.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' }); http.expectOne('/api/appointments/my?category=active').flush([summary]);
    fixture.componentInstance.onCancelled(); http.expectOne('/api/appointments/my?category=active').flush([]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Запис скасовано.'); expect(fixture.nativeElement.textContent).toContain('Активних записів поки немає');
  });
  it('explains each empty category and clears the cancellation notice when changing filters', () => {
    const fixture = TestBed.createComponent(AppointmentList); fixture.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' }); http.expectOne('/api/appointments/my?category=active').flush([]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Активних записів поки немає');
    fixture.componentInstance.onCancelled(); http.expectOne('/api/appointments/my?category=active').flush([]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Запис скасовано.');
    fixture.componentInstance.select('cancelled'); http.expectOne('/api/appointments/my?category=cancelled').flush([]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Скасованих записів поки немає');
    expect(fixture.nativeElement.textContent).not.toContain('Запис скасовано.');
    fixture.componentInstance.select('completed'); http.expectOne('/api/appointments/my?category=completed').flush([]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Завершених записів поки немає');
    (fixture.nativeElement.querySelector('.empty-action') as HTMLButtonElement).click(); http.expectOne('/api/appointments/my').flush([]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('У вас поки немає записів');
  });
  it('starts with active records and offers categories in priority order', () => {
    const fixture = TestBed.createComponent(AppointmentList); fixture.detectChanges();
    http.expectOne('/api/health').flush({ status: 'Healthy' });
    http.expectOne('/api/appointments/my?category=active').flush([summary]); fixture.detectChanges();
    const filters = Array.from(fixture.nativeElement.querySelectorAll('.filters button')) as HTMLButtonElement[];
    expect(filters.map(button => button.textContent?.trim())).toEqual(['Активні', 'Завершені', 'Скасовані', 'Усі']);
    expect(filters.map(button => button.getAttribute('aria-pressed'))).toEqual(['true', 'false', 'false', 'false']);
    filters[3].click(); http.expectOne('/api/appointments/my').flush([{ ...summary, status: 'Completed' }]); fixture.detectChanges();
    expect(filters[3].getAttribute('aria-pressed')).toBe('true');
    expect(fixture.nativeElement.textContent).toContain('Завершено');
  });
  it('renders details, history, participants and Kyiv dates without administrative fields', () => {
    const fixture = TestBed.createComponent(AppointmentDetail);
    Object.defineProperty(fixture.componentInstance, 'session', { value: signal({ name: 'Власник', phone: '+380000000000', roles: ['User'], mustChangePassword: false }) });
    fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    expect(fixture.nativeElement.textContent).toContain('Завантажуємо запис');
    http.expectOne('/api/appointments/my/one').flush(detail); fixture.detectChanges();
    const text = fixture.nativeElement.textContent as string;
    for (const value of ['Власник', '+380000000000', 'AA 1234 BB', '1HGCM82633A004352', 'Опис проблеми', 'Очікує огляду', 'Майстер', 'Маляр', '11:00', '10:00', '₴']) expect(text).toContain(value);
    expect(text).not.toContain('СЕКРЕТ'); expect(text).not.toContain('ВНУТРІШНЄ');
  });
  it('shows customer information, workers and status history while price changes are expandable', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, priceChanges: [{ oldPriceExact: '100', newPriceExact: '150', reason: 'Додаткові роботи', changedAtUtc: '2026-12-01T08:00:00Z' }] }); fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const sections = Array.from(root.querySelectorAll('section.profile-panel h2')).map(h => h.textContent?.trim());
    expect(sections).toEqual(['Загальна інформація', 'Терміни та вартість', 'Працівники', 'Історія статусів']);
    const histories = Array.from(root.querySelectorAll('details.customer-history')) as HTMLDetailsElement[];
    expect(histories.map(d => d.querySelector('summary')?.textContent?.trim())).toEqual(['Зміни вартості']);
    expect(histories.every(d => !d.open)).toBe(true);
    histories[0].open = true; expect(histories[0].textContent).toContain('Додаткові роботи');
    expect(Array.from(root.querySelectorAll('#customer-plan-heading + dl dt')).map(el => el.textContent?.trim())).toEqual(['Плановий початок', 'Орієнтовне завершення', 'Узгоджена вартість']);
    expect(root.querySelector('#customer-history-heading + .history')?.textContent).toContain('Очікує огляду');
    expect(root.textContent).not.toContain('ВНУТРІШНЄ');
  });
  it('shows actual dates to the owner and unknown for a legacy start', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, status: 'Completed', actualRepairStartedOn: null, actualRepairFinishedOn: '2026-12-20' }); fixture.detectChanges();
    const section = fixture.nativeElement.querySelector('section[aria-labelledby="customer-plan-heading"]') as HTMLElement;
    expect(section.textContent).toContain('Фактичний початок'); expect(section.textContent).toContain('Дата невідома');
    expect(section.textContent).toContain('Фактичне завершення'); expect(section.textContent).toContain('20.12.2026');
  });
  it('does not invent repair facts for cancellation before work and marks legacy active cancellation unknown', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    const cancelled = { ...detail, status: 'Cancelled', actualRepairStartedOn: null, actualRepairFinishedOn: null };
    http.expectOne('/api/appointments/my/one').flush({ ...cancelled, history: [{ fromStatus: 'Paused', toStatus: 'Cancelled', changedAtUtc: '2026-11-01T08:00:00Z' }, { fromStatus: 'Scheduled', toStatus: 'Cancelled', changedAtUtc: '2026-12-01T08:00:00Z' }] }); fixture.detectChanges();
    let section = fixture.nativeElement.querySelector('section[aria-labelledby="customer-plan-heading"]') as HTMLElement;
    expect(section.textContent).not.toContain('Фактичний початок');
    fixture.componentInstance.reload();
    http.expectOne('/api/appointments/my/one').flush({ ...cancelled, history: [{ fromStatus: 'Paused', toStatus: 'Cancelled', changedAtUtc: '2026-12-01T08:00:00Z' }] }); fixture.detectChanges();
    section = fixture.nativeElement.querySelector('section[aria-labelledby="customer-plan-heading"]') as HTMLElement;
    expect(section.textContent).toContain('Фактичний початок'); expect(section.textContent).toContain('Фактичне завершення');
    expect(section.textContent?.match(/Дата невідома/g)).toHaveLength(2);
  });
  it('shows the owner the reason and amounts for a repair price change', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, priceChanges: [{ oldPriceExact: '100', newPriceExact: '150', reason: 'Додаткові роботи', changedAtUtc: '2026-12-01T08:00:00Z' }] }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Додаткові роботи');
    expect(fixture.nativeElement.textContent).toContain('100,00 ₴'); expect(fixture.nativeElement.textContent).toContain('150,00 ₴');
  });
  it('shows calendar-only repair dates without inventing a midnight appointment', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, repairPlan: { ...plan, calendarDatesOnly: true, plannedStartUtc: '2026-11-19T22:00:00Z', estimatedFinishUtc: '2026-11-29T22:00:00Z' } }); fixture.detectChanges();
    const section = fixture.nativeElement.querySelector('section:nth-of-type(2)');
    expect(section.textContent).toContain('20.11.2026');
    expect(section.textContent).toContain('30.11.2026');
    expect(section.textContent).not.toContain('00:00');
  });
  it('distinguishes missing, session and retriable errors and handles absent optional data', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    http.expectOne('/api/appointments/my/one').flush(null, { status: 404, statusText: 'Not Found' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Запис не знайдено');
    fixture.componentInstance.reload(); http.expectOne('/api/appointments/my/one').flush(null, { status: 401, statusText: 'Unauthorized' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Сесію завершено');
    fixture.componentInstance.reload(); http.expectOne('/api/appointments/my/one').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити запис');
    fixture.componentInstance.reload(); http.expectOne('/api/appointments/my/one').flush({ ...detail, history: [], repairPlan: null, participants: null }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Вартість і терміни ще не узгоджені');
    expect(fixture.nativeElement.textContent).toContain('Історія статусів поки недоступна');
    expect(fixture.nativeElement.textContent).toContain('Дані про учасників поки недоступні');
  });
  it('does not display a foreign detail rejected by the owner-scoped API', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([{ ...summary, id: 'another' }]);
    http.expectOne('/api/appointments/my/one').flush(null, { status: 404, statusText: 'Not Found' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Запис не знайдено');
    expect(fixture.nativeElement.textContent).not.toContain('Опис проблеми');
    expect(fixture.nativeElement.querySelector('summary')).toBeNull();
  });
  it('refreshes details from the server after successful cancellation', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([{ ...summary, inspectionStartUtc: '2099-01-01T00:00:00Z' }]);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, inspectionStartUtc: '2099-01-01T00:00:00Z' }); fixture.detectChanges();
    const action = fixture.debugElement.query(By.directive(CancelAppointment)).componentInstance as CancelAppointment;
    expect(action.available()).toBe(true); action.confirm();
    http.expectOne('/api/auth/antiforgery').flush(null); http.expectOne('/api/appointments/one/cancel').flush(null);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, inspectionStartUtc: '2099-01-01T00:00:00Z', status: 'Cancelled' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Скасовано'); expect(fixture.nativeElement.querySelector('app-cancel-appointment summary')).toBeNull();
  });

});
