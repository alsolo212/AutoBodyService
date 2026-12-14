import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { AppointmentList } from './appointment-list/appointment-list';
import { AppointmentDetail } from './appointment-detail/appointment-detail';
import { CancelAppointment } from './cancel-appointment/cancel-appointment';
import { By } from '@angular/platform-browser';

const summary = { id: 'one', make: 'Марка', model: 'Модель', maskedVin: '*************4352', inspectionStartUtc: '2026-07-01T08:00:00Z', status: 'AwaitingInspection', repairPlan: null };
const plan = { agreedPriceExact: '1250.5', currency: 'UAH', plannedStartUtc: '2026-07-01T08:00:00Z', estimatedFinishUtc: '2026-12-01T08:00:00Z' };
const detail = { ...summary, vin: '1HGCM82633A004352', problemDescription: 'Опис проблеми', history: [{ fromStatus: null, toStatus: 'AwaitingInspection', changedAtUtc: '2026-12-01T08:00:00Z', actorName: 'СЕКРЕТ', reason: 'ВНУТРІШНЄ' }], repairPlan: plan, participants: [{ name: 'Майстер', specialization: 'Маляр', assignedAtUtc: 'ВНУТРІШНЄ' }], customerPhone: 'СЕКРЕТ' };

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
    expect(fixture.nativeElement.textContent).toContain('*************4352');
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
    expect(fixture.nativeElement.textContent).toContain('Скасовано'); expect(fixture.nativeElement.textContent).toContain('₴'); expect(fixture.nativeElement.textContent).toContain('Планові терміни');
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
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    expect(fixture.nativeElement.textContent).toContain('Завантажуємо запис');
    http.expectOne('/api/appointments/my/one').flush(detail); fixture.detectChanges();
    const text = fixture.nativeElement.textContent as string;
    for (const value of ['1HGCM82633A004352', 'Опис проблеми', 'Очікує огляду', 'Майстер', 'Маляр', '11:00', '10:00', '₴']) expect(text).toContain(value);
    expect(text).not.toContain('СЕКРЕТ'); expect(text).not.toContain('ВНУТРІШНЄ');
  });
  it('keeps customer details and participants visible while histories are expandable', () => {
    const fixture = TestBed.createComponent(AppointmentDetail); fixture.detectChanges();
    http.expectOne('/api/appointments/my').flush([]);
    http.expectOne('/api/appointments/my/one').flush({ ...detail, priceChanges: [{ oldPriceExact: '100', newPriceExact: '150', reason: 'Додаткові роботи', changedAtUtc: '2026-12-01T08:00:00Z' }] }); fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const sections = Array.from(root.querySelectorAll('section.profile-panel h2')).map(h => h.textContent?.trim());
    expect(sections).toEqual(['Автомобіль та огляд', 'Узгоджені вартість і терміни', 'Працівники']);
    const histories = Array.from(root.querySelectorAll('details.customer-history')) as HTMLDetailsElement[];
    expect(histories.map(d => d.querySelector('summary')?.textContent?.trim())).toEqual(['Історія статусів', 'Зміни вартості']);
    expect(histories.every(d => !d.open)).toBe(true);
    histories[1].open = true; expect(histories[1].textContent).toContain('Додаткові роботи');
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
    expect(section.textContent).toContain('20 листопада 2026');
    expect(section.textContent).toContain('30 листопада 2026');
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
