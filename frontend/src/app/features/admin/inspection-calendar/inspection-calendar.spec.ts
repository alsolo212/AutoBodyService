import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { InspectionCalendar } from './inspection-calendar';

describe('InspectionCalendar', () => {
  let http: HttpTestingController;
  const version = 'a7aa8564-66d2-4758-bdcb-c1177381d199';
  const appointment = { id: 'order-1', make: 'Test', model: 'Car', customerName: 'Client', status: 'AwaitingInspection', inspectionStartUtc: '2026-11-09T07:00:00Z' };
  beforeEach(() => { TestBed.configureTestingModule({ imports: [InspectionCalendar], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => http.verify());
  function load() {
    const slots = http.expectOne(r => r.url === '/api/inspection-slots'); const date = slots.request.params.get('date');
    slots.flush({ date, slots: [{ startUtc: '2026-11-09T07:30:00Z', endUtc: '2026-11-09T08:00:00Z' }] });
    http.expectOne(r => r.url === '/api/admin/inspection-calendar' && r.params.get('date') === date).flush([appointment]);
  }
  it('shows real bookings with customer and order links alongside free slots', () => {
    const fixture = TestBed.createComponent(InspectionCalendar); load(); fixture.detectChanges();
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Client'); expect(text).toContain('Test Car'); expect(text).toContain('Зайнято'); expect(text).toContain('Вільно');
    expect(fixture.nativeElement.querySelector('a[href="/admin/appointments/order-1"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('a[href^="/admin/prices?tab=schedule&date="]')).not.toBeNull();
    expect(fixture.nativeElement.textContent).not.toContain('Робочі дні та години');
  });
});
