import { CdkDragDrop } from '@angular/cdk/drag-drop';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AdminBoardCard } from '../appointment-details/admin-appointment-api';
import { ActiveAssignment, Employee } from '../employees/employees-api';
import { AssignmentBoard } from './assignment-board';

const car: AdminBoardCard = { id: 'order-1', make: 'Test', model: 'Car', customerName: 'Client', vin: 'VIN', status: 'InProgress', inspectionStartUtc: '2099-01-01T00:00:00Z', inspectionStartLocal: '2099-01-01T02:00:00+02:00', repairPlan: null, version: 1 };
const first: Employee = { id: 'worker-1', fullName: 'Один', specialization: 'Маляр', isActive: true, version: 1, currentAssignments: [] };
const second: Employee = { id: 'worker-2', fullName: 'Два', specialization: 'Рихтувальник', isActive: true, version: 1, currentAssignments: [] };
const inactive: Employee = { ...second, id: 'inactive', isActive: false };
const one: ActiveAssignment = { id: 'assignment-1', appointmentId: car.id, employeeId: first.id };
const two: ActiveAssignment = { id: 'assignment-2', appointmentId: car.id, employeeId: second.id };

describe('AssignmentBoard', () => {
  let http: HttpTestingController;
  beforeEach(() => { TestBed.configureTestingModule({ imports: [AssignmentBoard], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => http.verify());
  function flush(orders: AdminBoardCard[] = [car], employees: Employee[] = [first, second, inactive], assignments: ActiveAssignment[] = [], paused: AdminBoardCard[] = []) {
    const request = http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'InProgress' && req.params.get('page') === '1');
    request.flush({ items: orders, page: 1, pageSize: 100, total: orders.length });
    http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'Paused' && req.params.get('page') === '1').flush({ items: paused, page: 1, pageSize: 100, total: paused.length });
    http.expectOne('/api/admin/employees').flush(employees);
    http.expectOne('/api/admin/assignments?active=true').flush(assignments);
  }
  function create(assignments: ActiveAssignment[] = []) { const fixture = TestBed.createComponent(AssignmentBoard); fixture.detectChanges(); flush([car], [first, second, inactive], assignments); fixture.detectChanges(); return fixture; }
  it('shows paused assignments for each worker but does not offer them for new assignments', () => {
    const paused = { ...car, id: 'paused', status: 'Paused' as const, registrationNumber: 'TEST-42' };
    const firstPaused = { ...one, appointmentId: paused.id };
    const secondPaused = { ...two, appointmentId: paused.id };
    const fixture = TestBed.createComponent(AssignmentBoard); fixture.detectChanges();
    flush([car], [first, second], [firstPaused, secondPaused], [paused]); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-order-id="paused"]')).toBeNull();
    for (const assignment of [firstPaused, secondPaused]) {
      const element = fixture.nativeElement.querySelector(`[data-assignment-id="${assignment.id}"]`) as HTMLElement;
      expect(element.textContent).toContain('Призупинено');
      expect(element.textContent).toContain('TEST-42');
      expect(element.classList.contains('assigned-card--paused')).toBe(true);
    }
    expect(fixture.componentInstance.canAssign(paused, first.id)).toBe(false);
    expect(fixture.componentInstance.available(first.id)).toEqual([car]);
    fixture.componentInstance.release(firstPaused); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/assignments/assignment-1/release').flush(null);
    flush([car], [first, second], [secondPaused], [paused]); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-assignment-id="assignment-1"]')).toBeNull();
    expect(fixture.nativeElement.querySelector('[data-assignment-id="assignment-2"]').textContent).toContain('Призупинено');
  });
  it('loads later paused pages so assigned orders remain visible', () => {
    const paused = { ...car, id: 'paused-later', status: 'Paused' as const };
    const fixture = TestBed.createComponent(AssignmentBoard); fixture.detectChanges();
    http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'InProgress').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'Paused' && req.params.get('page') === '1').flush({ items: [], page: 1, pageSize: 100, total: 101 });
    http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'Paused' && req.params.get('page') === '2').flush({ items: [paused], page: 2, pageSize: 100, total: 101 });
    http.expectOne('/api/admin/employees').flush([first]);
    http.expectOne('/api/admin/assignments?active=true').flush([{ ...one, appointmentId: paused.id }]); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-assignment-id="assignment-1"]').textContent).toContain('Призупинено');
  });
  it('keeps an inactive worker visible for an existing paused assignment without allowing new ones', () => {
    const paused = { ...car, id: 'paused', status: 'Paused' as const };
    const retained = { ...one, employeeId: inactive.id, appointmentId: paused.id };
    const fixture = TestBed.createComponent(AssignmentBoard); fixture.detectChanges();
    flush([car], [first, inactive], [retained], [paused]); fixture.detectChanges();
    const worker = fixture.nativeElement.querySelector(`[data-employee-id="${inactive.id}"]`) as HTMLElement;
    expect(worker.textContent).toContain('Неактивний працівник');
    expect(worker.textContent).toContain('Призупинено');
    expect((worker.querySelector('.assignment-toggle') as HTMLButtonElement).disabled).toBe(true);
    expect(worker.querySelector('select')).toBeNull();
    expect(fixture.componentInstance.canAssign(car, inactive.id)).toBe(false);
    expect(worker.querySelector('[data-assignment-id="assignment-1"] button')).not.toBeNull();
  });
  it('reports a paused-orders load failure without showing stale assignments', () => {
    const fixture = create([one]); fixture.componentInstance.load();
    const orders = http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'InProgress');
    const paused = http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'Paused');
    const employees = http.expectOne('/api/admin/employees');
    const assignments = http.expectOne('/api/admin/assignments?active=true');
    paused.flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(orders.cancelled).toBe(true); expect(employees.cancelled).toBe(true); expect(assignments.cancelled).toBe(true);
    expect(fixture.componentInstance.assignments()).toEqual([]);
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити розподіл робіт');
  });
  it('shows the number on source and assigned cards only when present', () => {
    const fixture = TestBed.createComponent(AssignmentBoard); fixture.detectChanges();
    flush([{ ...car, registrationNumber: 'TEST-42' }, { ...car, id: 'without-number', registrationNumber: null }], [first], [one]); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-order-id="order-1"]').textContent).toContain('TEST-42');
    expect(fixture.nativeElement.querySelector('[data-assignment-id="assignment-1"]').textContent).toContain('TEST-42');
    expect(fixture.nativeElement.querySelector('[data-order-id="without-number"]').textContent).not.toContain('Номер:');
    expect(fixture.nativeElement.querySelector('[data-order-id="without-number"] .registration')).toBeNull();
    expect(fixture.nativeElement.querySelector('[data-order-id="order-1"] .registration').getAttribute('aria-label')).toBe('Номер автомобіля: TEST-42');
    expect(fixture.nativeElement.querySelector('[data-assignment-id="assignment-1"] h4').textContent).toContain('Test Car');
    expect(fixture.nativeElement.querySelector('[data-employee-id="worker-1"] .worker-heading').textContent).toContain('Маляр');
    expect(fixture.nativeElement.querySelector('[data-order-id="order-1"]').textContent).not.toContain('Client');
    expect(fixture.nativeElement.querySelector('[data-order-id="order-1"]').textContent).not.toContain('VIN');
    expect(fixture.nativeElement.querySelector('[data-assignment-id="assignment-1"]').textContent).not.toContain('Client');
  });
  it('opens the worker form above assignments and enables the action after selection', () => {
    const fixture = TestBed.createComponent(AssignmentBoard); fixture.detectChanges();
    const other = { ...car, id: 'order-2', registrationNumber: 'TEST-42' };
    flush([car, other], [first], [one]); fixture.detectChanges();
    const worker = fixture.nativeElement.querySelector('[data-employee-id="worker-1"]') as HTMLElement;
    const toggle = worker.querySelector('.assignment-toggle') as HTMLButtonElement;
    expect(worker.querySelector('select')).toBeNull();
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    toggle.click(); fixture.detectChanges();
    const form = worker.querySelector('.assignment-control') as HTMLElement;
    const select = form.querySelector('select') as HTMLSelectElement;
    const button = form.querySelector('button') as HTMLButtonElement;
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(form.nextElementSibling?.classList.contains('worker-drop')).toBe(true);
    expect(button.disabled).toBe(true);
    expect(select.options.length).toBe(2);
    expect(select.options[1].textContent).toContain('TEST-42 — Test Car');
    expect(select.textContent).not.toContain('Client');
    select.value = other.id; select.dispatchEvent(new Event('change')); fixture.detectChanges();
    expect(button.disabled).toBe(false);
    toggle.click(); fixture.detectChanges();
    expect(worker.querySelector('select')).toBeNull();
    toggle.click(); fixture.detectChanges();
    expect((worker.querySelector('.assignment-control button') as HTMLButtonElement).disabled).toBe(true);
  });
  it('keeps the board mounted during a post-drag refresh', () => {
    const fixture = create(); const component = fixture.componentInstance;
    const board = fixture.nativeElement.querySelector('#assignment-source');
    const drop = { previousContainer: { id: 'assignment-source' }, container: { data: first }, item: { data: car }, isPointerOverContainer: true } as unknown as CdkDragDrop<Employee, AdminBoardCard[], AdminBoardCard>;
    component.dropped(drop); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/assignments').flush(one); fixture.detectChanges();
    expect(component.loading()).toBe(true);
    expect(fixture.nativeElement.querySelector('#assignment-source')).toBe(board);
    expect(fixture.nativeElement.querySelector('[data-employee-id="worker-1"]')).not.toBeNull();
    flush([car], [first, second], [one]); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#assignment-source')).toBe(board);
    expect(fixture.nativeElement.querySelector('[data-assignment-id="assignment-1"]')).not.toBeNull();
  });
  it('loads all pages, keeps assigned orders in the source and hides inactive workers', () => {
    const fixture = TestBed.createComponent(AssignmentBoard); fixture.detectChanges();
    http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'InProgress' && req.params.get('page') === '1').flush({ items: [car], page: 1, pageSize: 100, total: 101 });
    http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'InProgress' && req.params.get('page') === '2').flush({ items: [{ ...car, id: 'order-2' }], page: 2, pageSize: 100, total: 101 });
    http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'Paused').flush({ items: [], page: 1, pageSize: 100, total: 0 });
    http.expectOne('/api/admin/employees').flush([first, second, inactive]);
    http.expectOne('/api/admin/assignments?active=true').flush([one, two]); fixture.detectChanges();
    expect(fixture.componentInstance.orders().map(o => o.id)).toEqual(['order-1', 'order-2']);
    expect(fixture.nativeElement.querySelectorAll('#assignment-source .order-card').length).toBe(2);
    expect(fixture.nativeElement.querySelectorAll('.worker').length).toBe(2);
    expect(fixture.nativeElement.querySelectorAll('.assigned-card').length).toBe(2);
    expect(fixture.componentInstance.canAssign(car, first.id)).toBe(false);
    expect(fixture.componentInstance.canAssign(car, inactive.id)).toBe(false);
    expect(fixture.componentInstance.canAssign({ ...car, status: 'Scheduled' }, first.id)).toBe(false);
  });
  it('keyboard assignment waits for success and reloads authoritative data', () => {
    const fixture = create([one]); const component = fixture.componentInstance;
    component.select(second.id, car.id); component.assignSelected(second);
    http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/admin/assignments');
    expect(request.request.body).toEqual({ appointmentId: car.id, employeeId: second.id });
    expect(component.assignments()).toEqual([one]);
    request.flush(two); expect(component.assignments()).toEqual([one]);
    flush([car], [first, second], [one, two]); fixture.detectChanges();
    expect(component.assignments()).toEqual([one, two]); expect(component.orders()).toEqual([car]);
    expect(fixture.nativeElement.querySelectorAll('.assigned-card').length).toBe(2);
  });
  it('drag copies only a valid source order and ignores invalid drops', () => {
    const fixture = create(); const component = fixture.componentInstance;
    const drop = { previousContainer: { id: 'assignment-source' }, container: { data: first }, item: { data: car }, isPointerOverContainer: true } as unknown as CdkDragDrop<Employee, AdminBoardCard[], AdminBoardCard>;
    component.dropped({ ...drop, isPointerOverContainer: false }); component.dropped({ ...drop, previousContainer: { id: 'other' } } as typeof drop);
    component.dropped({ ...drop, container: { data: inactive } } as typeof drop);
    http.expectNone('/api/auth/antiforgery');
    component.dropped(drop); http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/admin/assignments'); expect(request.request.body).toEqual({ appointmentId: car.id, employeeId: first.id });
    request.flush(one); flush([car], [first, second], [one]);
    expect(component.orders()).toEqual([car]); expect(component.assignments()).toEqual([one]);
  });
  it('releases only the selected assignment and refreshes without changing the source order', () => {
    const fixture = create([one, two]); const component = fixture.componentInstance;
    component.release(one); http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/admin/assignments/assignment-1/release');
    expect(request.request.method).toBe('PATCH'); expect(component.assignments()).toEqual([one, two]);
    request.flush(null); flush([car], [first, second], [two]); fixture.detectChanges();
    expect(component.assignments()).toEqual([two]); expect(component.orders()).toEqual([car]);
    expect(fixture.nativeElement.querySelectorAll('.assigned-card').length).toBe(1);
  });
  it('reports conflicts without optimistic changes and reloads server state', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.assign(car, first); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/assignments').flush(null, { status: 409, statusText: 'Conflict' });
    expect(component.assignments()).toEqual([]); expect(component.actionError()).toContain('Дані змінилися');
    flush([car], [first, second], [one]); fixture.detectChanges();
    expect(component.assignments()).toEqual([one]); expect(fixture.nativeElement.textContent).toContain('Дані змінилися');
  });
  it('refreshes a release conflict and keeps the other worker and source order', () => {
    const fixture = create([one, two]); const component = fixture.componentInstance;
    component.release(one); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/assignments/assignment-1/release').flush(null, { status: 409, statusText: 'Conflict' });
    expect(component.assignments()).toEqual([one, two]); expect(component.actionError()).toContain('Дані змінилися');
    flush([car], [first, second], [two]); fixture.detectChanges();
    expect(component.assignments()).toEqual([two]); expect(component.orders()).toEqual([car]);
    expect(fixture.nativeElement.querySelectorAll('#assignment-source .order-card').length).toBe(1);
    expect(fixture.nativeElement.querySelectorAll('.assigned-card').length).toBe(1);
    expect(fixture.nativeElement.querySelector(`[data-employee-id="${second.id}"] .assigned-card`)).not.toBeNull();
  });
  it('keeps failed mutations unchanged and hides stale data when the refresh fails', () => {
    const fixture = create([one]); const component = fixture.componentInstance;
    component.release(one); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/assignments/assignment-1/release').flush(null, { status: 500, statusText: 'Error' });
    expect(component.assignments()).toEqual([one]); expect(component.loading()).toBe(true);
    expect(component.actionError()).toContain('Не вдалося завершити призначення');
    const orders = http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'InProgress');
    const paused = http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'Paused');
    const employees = http.expectOne('/api/admin/employees'); const assignments = http.expectOne('/api/admin/assignments?active=true');
    orders.flush(null, { status: 500, statusText: 'Error' }); expect(paused.cancelled).toBe(true); expect(employees.cancelled).toBe(true); expect(assignments.cancelled).toBe(true); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.worker')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити розподіл робіт');
  });
  it('shows forbidden and empty states and does not show stale data after a failed refresh', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.load();
    const orders = http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'InProgress');
    const paused = http.expectOne(req => req.url === '/api/admin/appointments' && req.params.get('status') === 'Paused');
    const employees = http.expectOne('/api/admin/employees'); const assignments = http.expectOne('/api/admin/assignments?active=true');
    orders.flush(null, { status: 403, statusText: 'Forbidden' }); expect(paused.cancelled).toBe(true); expect(employees.cancelled).toBe(true); expect(assignments.cancelled).toBe(true); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Доступ до розподілу робіт заборонено');
    expect(component.orders()).toEqual([]);
    component.load(); flush([], [], []); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Замовлень у роботі немає');
    expect(fixture.nativeElement.textContent).toContain('Активних працівників немає');
  });
});
