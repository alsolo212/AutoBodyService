import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { InspectionCalendar } from './inspection-calendar';
import { CalendarAppointment } from './inspection-calendar-api';

describe('InspectionCalendar', () => {
  let http: HttpTestingController;
  const appointment: CalendarAppointment = { id: 'order-1', make: 'Test', model: 'Car', customerName: 'Client', status: 'AwaitingInspection', inspectionPerformed: false, inspectionStartUtc: '2026-11-09T07:00:00Z' };
  beforeEach(() => { TestBed.configureTestingModule({ imports: [InspectionCalendar], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => http.verify());
  function load(appointments = [appointment]) {
    const slots = http.expectOne(r => r.url === '/api/inspection-slots'); const date = slots.request.params.get('date');
    slots.flush({ date, slots: [{ startUtc: '2026-11-09T07:30:00Z', endUtc: '2026-11-09T08:00:00Z' }] });
    http.expectOne(r => r.url === '/api/admin/inspection-calendar' && r.params.get('date') === date).flush(appointments);
  }
  it('shows real bookings with customer and order links alongside free slots', () => {
    const fixture = TestBed.createComponent(InspectionCalendar); load(); fixture.detectChanges();
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Client'); expect(text).toContain('Test Car'); expect(text).toContain('Очікує огляду'); expect(text).toContain('Вільно');
    expect(text).toContain('Усього записів: 1'); expect(text).not.toContain('Зайнято'); expect(text).not.toContain('ОБРАНА ДАТА');
    expect(fixture.nativeElement.querySelector('a[href="/admin/appointments/order-1"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.appointment-card__time').textContent).toContain('09:00 – 09:30');
    expect(fixture.nativeElement.querySelector('a[href^="/admin/prices?tab=schedule&date="]')).not.toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('Робочі дні та години');
  });
  it('shows confirmed and cancelled inspections without treating elapsed time as confirmation', () => {
    const fixture = TestBed.createComponent(InspectionCalendar);
    load([appointment, { ...appointment, id: 'confirmed', inspectionPerformed: true },
      { ...appointment, id: 'cancelled', status: 'Cancelled', inspectionPerformed: true }]); fixture.detectChanges();
    const cards = Array.from(fixture.nativeElement.querySelectorAll('.appointment-card') as NodeListOf<HTMLElement>);
    expect(cards.map(card => card.querySelector('.appointment-card__status')?.textContent?.trim())).toEqual(['Очікує огляду', 'Оглянуто', 'Оглянуто · Скасовано']);
    expect(cards[2].classList.contains('appointment-card--cancelled')).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Усього записів: 3');
  });
  it('marks a conflicting unperformed inspection as needing rescheduling', () => {
    const fixture = TestBed.createComponent(InspectionCalendar);
    load([{ ...appointment, needsReschedule: true }]); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.appointment-card__status').textContent).toContain('Потребує перенесення');
  });
  it('shows the booked time for inspected cards and clarifies a different or unknown inspection date', () => {
    const fixture = TestBed.createComponent(InspectionCalendar);
    load([{ ...appointment, id: 'same-day', inspectionPerformed: true, inspectionPerformedOn: '2026-11-09' },
      { ...appointment, id: 'different-day', inspectionPerformed: true, inspectionPerformedOn: '2026-11-10' },
      { ...appointment, id: 'unknown-day', inspectionPerformed: true }]);
    fixture.componentInstance.displayedDate.set('2026-11-09'); fixture.detectChanges();
    let cards = Array.from(fixture.nativeElement.querySelectorAll('.appointment-card') as NodeListOf<HTMLElement>);
    expect(cards[0].querySelector('.appointment-card__time')?.textContent).toContain('09:00 – 09:30');
    expect(cards[0].textContent).not.toContain('Дата запису:');
    expect(cards[0].classList.contains('appointment-card--inspected')).toBe(true);
    expect(cards[2].textContent).toContain('Фактична дата невідома');
    fixture.componentInstance.displayedDate.set('2026-11-10'); fixture.detectChanges();
    cards = Array.from(fixture.nativeElement.querySelectorAll('.appointment-card') as NodeListOf<HTMLElement>);
    expect(cards[1].textContent).toContain('Дата запису: 9 листопада 2026');
  });
  it('renders zero bookings and a localized date without changing the date on timezone conversion', () => {
    const fixture = TestBed.createComponent(InspectionCalendar); load([]); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Усього записів: 0');
    expect(fixture.nativeElement.textContent).toContain('На цю дату записів немає');
    expect(fixture.componentInstance.formatSelectedDate('2026-12-15')).toContain('15 грудня 2026');
    expect(fixture.componentInstance.formatTime('2026-10-25T00:30:00Z')).toContain('UTC+03:00');
    expect(fixture.componentInstance.formatTime('2026-10-25T01:30:00Z')).toContain('UTC+02:00');
  });
});
