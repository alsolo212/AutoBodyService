import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Component, EventEmitter, Input, Output } from '@angular/core';
import { FormControl } from '@angular/forms';
import { problemDescriptionValidator } from './problem-description-validator';
import { ActivatedRoute, Router, provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { Booking } from './booking';
import { AvailabilityCalendar } from '../availability-calendar/availability-calendar';

@Component({ selector: 'app-availability-calendar', template: '' })
class CalendarStub {
  @Input() today = '';
  @Input() selectedDate = '';
  @Input() revision = 0;
  @Output() selectedDateChange = new EventEmitter<string>();
}

describe('Booking', () => {
  let http: HttpTestingController;
  const slot = '2027-10-15T08:00:00Z';
  beforeEach(() => { vi.useFakeTimers(); vi.setSystemTime(new Date('2027-10-01T00:00:00Z')); TestBed.configureTestingModule({ imports: [Booking], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] }).overrideComponent(Booking, { remove: { imports: [AvailabilityCalendar] }, add: { imports: [CalendarStub] } }); });
  afterEach(() => { http?.verify(); vi.useRealTimers(); });
  function setup() {
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(Booking);
    const component = fixture.componentInstance;
    component.form.controls.date.setValue('2027-10-15');
    http.expectOne(r => r.url === '/api/inspection-slots' && r.params.get('date') === '2027-10-15').flush({ slots: [{ startUtc: slot, endUtc: '2027-10-15T08:30:00Z' }] });
    fixture.detectChanges();
    return { fixture, component };
  }
  function fill(component: Booking) {
    component.form.controls.slot.setValue(slot); component.next();
    component.form.patchValue({ vin: '1HGCM82633A004352', make: ' Test ', model: ' Model ', problem: ' Опис ' }); component.next(); component.next();
  }
  it('requires a free slot, valid VIN, vehicle and a nonblank problem before confirmation', () => {
    const { component } = setup(); component.next(); expect(component.step()).toBe(1);
    component.form.controls.slot.setValue(slot); component.next(); expect(component.step()).toBe(2);
    component.form.patchValue({ vin: 'invalid', make: ' ', model: 'Model' }); component.next(); expect(component.step()).toBe(2);
    component.form.patchValue({ vin: '1HGCM82633A004352', make: 'Make' }); component.next(); expect(component.step()).toBe(3);
    component.form.controls.problem.setValue('   '); component.next(); expect(component.step()).toBe(3);
    component.form.controls.problem.setValue('Проблема'); component.next(); expect(component.step()).toBe(4);
  });
  it('posts the selected UTC slot and trimmed details after antiforgery and opens confirmation', () => {
    const { component } = setup(); const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true); fill(component); component.submit();
    http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/appointments');
    expect(request.request.body).toEqual({ inspectionStartUtc: slot, registrationNumber: null, vin: '1HGCM82633A004352', make: 'Test', model: 'Model', problemDescription: 'Опис' });
    request.flush({ id: 'id', inspectionStartUtc: slot, status: 'AwaitingInspection' });
    expect(navigate).toHaveBeenCalledWith(['/account/book/success'], { state: { inspectionStartUtc: slot } });
  });
  it('accepts an omitted VIN and hides it from the confirmation', () => {
    const { fixture, component } = setup(); vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true); component.form.controls.slot.setValue(slot); component.next();
    component.form.patchValue({ vin: '', make: 'Test', model: 'Car', problem: 'Пошкоджено двері' }); component.next(); component.next(); fixture.detectChanges();
    expect(component.step()).toBe(4); expect(fixture.nativeElement.querySelector('.summary')?.textContent).not.toContain('VIN');
    component.submit(); http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/appointments'); expect(request.request.body.vin).toBeNull(); expect(request.request.body.registrationNumber).toBeNull();
    request.flush({ id: 'id', inspectionStartUtc: slot, status: 'AwaitingInspection' });
  });
  it.each([false, true])('shows and submits an optional vehicle number in booking mode guest=%s', guest => {
    if (guest) TestBed.overrideProvider(ActivatedRoute, { useValue: { snapshot: { data: { guestBooking: true } } } });
    const { fixture, component } = setup();
    if (guest) component.form.patchValue({ customerName: 'Клієнт', customerPhone: '+380000000001' });
    else vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    component.form.controls.slot.setValue(slot); component.next(); fixture.detectChanges();
    const inputs = Array.from(fixture.nativeElement.querySelectorAll('[formcontrolname]') as NodeListOf<HTMLElement>).map(input => input.getAttribute('formcontrolname'));
    expect(inputs).toEqual(['registrationNumber', 'vin', 'make', 'model']);
    expect(fixture.nativeElement.textContent).toContain('Номер автомобіля (необов’язково)');
    expect(fixture.nativeElement.textContent).toContain('VIN-код (необов’язково)');
    component.form.patchValue({ registrationNumber: '  ZZ-42  ', make: 'Test', model: 'Car', problem: 'Пошкоджено двері' });
    component.next(); component.next(); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.summary')?.textContent).toContain('ZZ-42');
    component.submit(); http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne(guest ? '/api/admin/appointments/guest' : '/api/appointments');
    expect(request.request.body.registrationNumber).toBe('ZZ-42');
    request.flush({ id: 'id', inspectionStartUtc: slot, status: 'AwaitingInspection' });
  });
  it('rejects invalid registration numbers before continuing', () => {
    const { component } = setup(); component.form.controls.slot.setValue(slot); component.next();
    component.form.patchValue({ registrationNumber: 'TEST\u0001-42', make: 'Test', model: 'Car' }); component.next();
    expect(component.step()).toBe(2);
    component.form.controls.registrationNumber.setValue('X'.repeat(33)); component.next(); expect(component.step()).toBe(2);
    component.form.controls.registrationNumber.setValue(''); component.next(); expect(component.step()).toBe(3);
  });
  it('blocks duplicate submissions while pending and permits retry after a network failure', () => {
    const { component } = setup();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    fill(component); component.submit(); component.submit();
    expect(component.submitting()).toBe(true);
    http.expectOne('/api/auth/antiforgery').flush(null);
    const pending = http.expectOne('/api/appointments');
    component.submit(); http.expectNone('/api/appointments');
    pending.error(new ProgressEvent('error'));
    expect(component.submitting()).toBe(false);
    expect(component.submitError()).toContain('Перевірте з’єднання');
    component.submit(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/appointments').flush({ id: 'id', inspectionStartUtc: slot, status: 'AwaitingInspection' });
    expect(navigate).toHaveBeenCalledOnce();
  });
  it('preserves vehicle details after a conflict and reloads availability for another choice', () => {
    const { component } = setup(); fill(component); component.submit(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/appointments').flush({}, { status: 409, statusText: 'Conflict' });
    expect(component.step()).toBe(1); expect(component.conflict()).toBe(true); expect(component.form.controls.slot.value).toBe('');
    expect(component.form.controls.problem.value).toBe(' Опис '); expect(component.form.controls.vin.value).toBe('1HGCM82633A004352');
    http.expectOne(r => r.url === '/api/inspection-slots' && r.params.get('date') === '2027-10-15').flush({ slots: [] });
  });
  it('uses Kyiv time for the displayed slot and shows an empty availability message', () => {
    const { fixture, component } = setup(); expect(fixture.nativeElement.textContent).toContain('11:00');
    component.form.controls.date.setValue('2027-10-16'); http.expectOne(r => r.url === '/api/inspection-slots').flush({ slots: [] }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('На цю дату вільного часу немає');
  });
  it('distinguishes repeated Kyiv times and submits the selected UTC instant', () => {
    const { fixture, component } = setup();
    component.form.controls.date.setValue('2027-10-31');
    http.expectOne(r => r.url === '/api/inspection-slots').flush({ slots: [
      { startUtc: '2027-10-31T00:00:00Z', endUtc: '2027-10-31T00:30:00Z' },
      { startUtc: '2027-10-31T01:00:00Z', endUtc: '2027-10-31T01:30:00Z' },
    ] }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('03:00 (UTC+03:00)');
    expect(fixture.nativeElement.textContent).toContain('03:00 (UTC+02:00)');
    const second = fixture.nativeElement.querySelectorAll('input[type=radio]')[1] as HTMLInputElement;
    second.checked = true; second.dispatchEvent(new Event('change'));
    expect(component.form.controls.slot.value).toBe('2027-10-31T01:00:00Z'); component.next();
    component.form.patchValue({ vin: '1HGCM82633A004352', make: 'Test', model: 'Model', problem: 'Issue' }); component.next(); component.next(); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('03:00 (UTC+02:00)');
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    component.submit(); http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/appointments'); expect(request.request.body.inspectionStartUtc).toBe('2027-10-31T01:00:00Z');
    request.flush({ id: 'id', inspectionStartUtc: '2027-10-31T01:00:00Z', status: 'AwaitingInspection' });
  });

  it.each([
    '', '   ', '!!!', '...', '???!!!', ',,,;;;', '12345', '🚗🔧', '\u0301',
    'https://example.invalid/video.mp4', 'https://example.invalid/video.mp4?items=a,b;size=large',
    'https://example.invalid/photo(1).jpg', 'https://example.invalid/a,b/video.mp4',
    'https://example.invalid/video.mp4?caption=подряпина', 'https://example.invalid/video.mp4?x=1,подряпина',
    '(example.invalid),',
    'https://example.invalid/%D1%84%D0%BE%D1%82%D0%BE.jpg?x=a%2Cb',
    'https://example.invalid/a.jpg\nhttps://example.invalid/b.mp4',
    '(https://example.invalid/a.jpg), [https://example.invalid/b.mp4] !!!',
    'Дивіться відео за посиланням: https://example.invalid/watch?v=1',
    'Смотрите видео и https://example.invalid/video.mp4',
    'Смотрите это видео: https://example.invalid/video.mp4',
    'See the photo: www.example.invalid/picture.jpg',
    'example.invalid/photo.jpg; example.invalid/video.mp4',
    'https://example.invalid/video.mp4 ... 123',
  ])('rejects a missing or link-only description: %s', value => {
    expect(problemDescriptionValidator(new FormControl(value))).not.toBeNull();
  });
  it.each([
    'Вм’ятина', "Вм'ятина", "Вм'ятина на дверях", 'Подряпина', 'Бампер!',
    'Пошкоджено бампер', '2 подряпини на дверях', 'Не зачиняються двері', 'Подряпина!!!',
    'Після удару тріснув задній бампер.', 'Її ґанок — є і', '傷', '𐐀', '𐐀 https://example.invalid/video.mp4',
    'Не зачиняються задні двері', 'Задній бампер тріснув після удару',
    'Вм’ятина на дверях https://example.invalid/video.mp4',
    'https://example.invalid/video.mp4, подряпина на дверях',
    "https://example.invalid/video.mp4?caption=подряпина\nВм'ятина",
    'Смотрите видео: помято крыло https://example.invalid/video.mp4',
    'Подряпина: https://example.invalid/a.jpg; https://example.invalid/b.mp4',
  ])('accepts a written problem with or without links: %s', value => {
    expect(problemDescriptionValidator(new FormControl(value))).toBeNull();
  });
  it('keeps the description step open and explains why a media link is insufficient', () => {
    const { fixture, component } = setup(); component.form.controls.slot.setValue(slot); component.next();
    component.form.patchValue({ vin: '1HGCM82633A004352', make: 'Test', model: 'Model' }); component.next();
    component.form.controls.problem.setValue('Дивіться відео: https://example.invalid/video.mp4'); component.next(); fixture.detectChanges();
    expect(component.step()).toBe(3); expect(fixture.nativeElement.textContent).toContain('Опишіть проблему автомобіля словами. Лише символів або посилання недостатньо.');
    expect(fixture.nativeElement.textContent).toContain('Відокремте текст від посилання пробілом або новим рядком');
    http.expectNone('/api/appointments');
    component.form.controls.problem.setValue('!!!'); component.next(); fixture.detectChanges();
    expect(component.step()).toBe(3); expect(component.form.controls.problem.hasError('descriptionRequired')).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Лише символів або посилання недостатньо.');
    component.form.controls.problem.setValue('Вм’ятина https://example.invalid/video.mp4'); component.next(); expect(component.step()).toBe(4);
  });

});
