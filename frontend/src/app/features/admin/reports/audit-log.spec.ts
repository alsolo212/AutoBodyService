import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AuthService } from '../../../core/auth';
import { AuditLog, auditDetails } from './audit-log';

const session = { name: 'Test', phone: '+380000000099', roles: ['SuperAdmin'], mustChangePassword: false };
const entry = { id: '1', occurredAtUtc: '2026-10-25T01:30:00Z', actorId: 'actor-id', actorName: 'Олена', actorRoles: ['Admin', 'User'], objectName: null, action: 'ExpenseCorrected', objectType: 'MonthlyExpense', objectId: 'expense-id', details: { before: { amountExact: '9007199254740993.125', hasDescription: true }, after: { amountExact: '12.34', hasDescription: false }, descriptionChanged: true } };

describe('AuditLog', () => {
  let http: HttpTestingController; let auth: AuthService;
  beforeEach(() => {
    TestBed.configureTestingModule({ imports: [AuditLog], providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController); auth = TestBed.inject(AuthService); auth.session.set(session);
  });
  afterEach(() => http.verify());
  async function create() {
    const fixture = TestBed.createComponent(AuditLog);
    const request = http.expectOne(req => req.url === '/api/admin/audit-log');
    request.flush({ total: 11, page: 1, pageSize: 10, items: [entry] });
    await fixture.whenStable(); return fixture;
  }
  it('renders readable facts, exact safe details and no mutation controls', async () => {
    const fixture = await create(); const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Олена'); expect(fixture.nativeElement.querySelector('td[data-label="Виконавець"] .audit-note').textContent.trim()).toBe('Admin');
    expect(text).toContain('Ролі на момент дії: Admin, User'); expect(text).toContain('actor-id'); expect(text).toContain('expense-id'); expect(text).toContain('UTC+02:00');
    expect(text).toContain('Виправлення витрати'); expect(text).toContain('9007199254740993,125 ₴');
    expect(fixture.nativeElement.querySelector('#audit-filters').hidden).toBe(true);
    expect(fixture.nativeElement.querySelector('.audit-diagnostics').open).toBe(false);
    expect(fixture.nativeElement.querySelector('button[aria-label*="Видалити"]')).toBeNull();
    expect(fixture.nativeElement.querySelector('button[aria-label*="Редагувати"]')).toBeNull();
    expect(auditDetails(entry)).toContain('Стало: 12,34 ₴; опис: ні');
  });
  it('sends Kyiv dates as exclusive UTC bounds across the autumn clock change', async () => {
    const fixture = await create(); const component = fixture.componentInstance;
    component.form.setValue({ fromDate: '2026-10-25', toDate: '2026-10-25', action: 'ExpenseCorrected', actorName: ' Олена ', direction: 'asc' });
    component.apply();
    const req = http.expectOne(r => r.url === '/api/admin/audit-log');
    expect(req.request.params.get('fromUtc')).toBe('2026-10-24T21:00:00.000Z');
    expect(req.request.params.get('toUtc')).toBe('2026-10-25T22:00:00.000Z');
    expect(req.request.params.get('action')).toBe('ExpenseCorrected'); expect(req.request.params.get('actorName')).toBe('Олена');
    expect(req.request.params.get('direction')).toBe('asc');
    expect(component.activeFilters()).toContain('Виконавець: Олена');
    req.flush({ total: 11, page: 1, pageSize: 10, items: [entry] });
    component.changePage(1); const next = http.expectOne(r => r.url === '/api/admin/audit-log'); expect(next.request.params.get('page')).toBe('2');
    next.flush({ total: 11, page: 2, pageSize: 10, items: [] }); await fixture.whenStable();
    expect(fixture.nativeElement.textContent).toContain('За цими умовами подій немає');
  });
  it('rejects reversed dates without sending a request', async () => {
    const fixture = await create(); fixture.componentInstance.form.patchValue({ fromDate: '2026-11-02', toDate: '2026-11-01' });
    fixture.componentInstance.apply(); await fixture.whenStable();
    expect(fixture.nativeElement.textContent).toContain('Перевірте дати'); http.expectNone(r => r.url === '/api/admin/audit-log');
  });
  it('preserves applied Kyiv date bounds when confirming an actor filter', async () => {
    const fixture = await create(); const component = fixture.componentInstance;
    component.form.patchValue({ fromDate: '2026-03-29', toDate: '2026-03-29' }); component.apply();
    http.expectOne(r => r.url === '/api/admin/audit-log').flush({ total: 1, page: 1, pageSize: 10, items: [entry] });
    component.form.patchValue({ fromDate: '2026-04-01' });
    const dialog: HTMLDialogElement = fixture.nativeElement.querySelector('dialog');
    dialog.showModal = vi.fn(); dialog.close = vi.fn();
    fixture.nativeElement.querySelector('.audit-actor').click(); await fixture.whenStable();
    expect(dialog.showModal).toHaveBeenCalledOnce();
    expect(dialog.textContent).toContain('Олена');
    http.expectNone(r => r.url === '/api/admin/audit-log');
    (dialog.querySelector('.button--primary') as HTMLButtonElement).click();
    const request = http.expectOne(r => r.url === '/api/admin/audit-log');
    expect(request.request.params.get('fromUtc')).toBe('2026-03-28T22:00:00.000Z');
    expect(request.request.params.get('toUtc')).toBe('2026-03-29T21:00:00.000Z');
    expect(request.request.params.get('actorId')).toBe('actor-id');
    expect(component.activeFilters()).toContain('Події виконавця: Олена');
    request.flush({ total: 0, page: 1, pageSize: 10, items: [] });
  });
  it('cancels the actor dialog without filtering the journal', async () => {
    const fixture = await create(); const dialog: HTMLDialogElement = fixture.nativeElement.querySelector('dialog');
    dialog.showModal = vi.fn(); dialog.close = vi.fn(() => dialog.dispatchEvent(new Event('close')));
    fixture.nativeElement.querySelector('.audit-actor').click(); await fixture.whenStable();
    (dialog.querySelector('.button--secondary') as HTMLButtonElement).click(); await fixture.whenStable();
    expect(dialog.close).toHaveBeenCalledOnce(); expect(fixture.componentInstance.pendingActor()).toBeNull();
    expect(fixture.componentInstance.activeFilters()).toEqual([]); http.expectNone(r => r.url === '/api/admin/audit-log');
  });
  it('toggles the filter form and announces its state', async () => {
    const fixture = await create(); const toggle: HTMLButtonElement = fixture.nativeElement.querySelector('.audit-filter-toggle');
    const form: HTMLFormElement = fixture.nativeElement.querySelector('#audit-filters');
    expect(toggle.getAttribute('aria-expanded')).toBe('false'); expect(form.hidden).toBe(true);
    toggle.click(); await fixture.whenStable();
    expect(toggle.getAttribute('aria-expanded')).toBe('true'); expect(form.hidden).toBe(false);
    toggle.click(); await fixture.whenStable(); expect(form.hidden).toBe(true);
  });
  it('shows unavailable historical roles and object names without inventing values', async () => {
    const fixture = await create();
    expect(fixture.componentInstance.roles({ ...entry, actorRoles: null })).toBe('Роль невідома');
    expect(fixture.componentInstance.roles({ ...entry, actorRoles: [] })).toBe('Без ролі');
    expect(fixture.componentInstance.roles({ ...entry, actorRoles: ['User', 'SuperAdmin', 'Admin'] })).toBe('SuperAdmin');
    fixture.componentInstance.result.set({ total: 1, page: 1, pageSize: 10, items: [{ ...entry, objectType: 'PriceListItem', objectName: null }] });
    await fixture.whenStable();
    expect(fixture.nativeElement.textContent).toContain('Назва недоступна');
    fixture.componentInstance.result.set({ total: 1, page: 1, pageSize: 10, items: [{ ...entry, objectType: 'PriceListItem', objectName: 'Фарбування' }] });
    await fixture.whenStable();
    expect(fixture.nativeElement.textContent).toContain('Фарбування');
  });
  it('shows a readable landing section for a settings audit event', async () => {
    const fixture = await create();
    fixture.componentInstance.result.set({ total: 1, page: 1, pageSize: 10, items: [{ ...entry, action: 'LandingSectionChanged', objectType: 'LandingSection', objectId: 'Hero', details: {} }] });
    await fixture.whenStable();
    expect(fixture.nativeElement.textContent).toContain('Зміна головної сторінки');
    expect(fixture.nativeElement.textContent).toContain('Перший екран');
  });
  it('resets applied filters and removes the active summary', async () => {
    const fixture = await create(); const component = fixture.componentInstance;
    component.form.patchValue({ actorName: 'Олена' }); component.apply();
    http.expectOne(r => r.params.get('actorName') === 'Олена').flush({ total: 0, page: 1, pageSize: 10, items: [] });
    component.reset();
    const request = http.expectOne(r => r.url === '/api/admin/audit-log');
    expect(request.request.params.has('actorName')).toBe(false); expect(component.activeFilters()).toEqual([]);
    request.flush({ total: 0, page: 1, pageSize: 10, items: [] });
  });
  it('clears data on session revocation and ignores the pending response', async () => {
    const fixture = await create(); fixture.componentInstance.load(); const pending = http.expectOne(r => r.url === '/api/admin/audit-log');
    auth.invalidateSession(); await fixture.whenStable(); expect(pending.cancelled).toBe(true); expect(fixture.componentInstance.result()).toBeNull();
  });
  it('rechecks session after 403 and invalidates it on 401', async () => {
    const fixture = await create(); fixture.componentInstance.load();
    http.expectOne(r => r.url === '/api/admin/audit-log').flush(null, { status: 403, statusText: 'Forbidden' });
    http.expectOne('/api/auth/session').flush(session); await fixture.whenStable(); expect(fixture.componentInstance.error()).toContain('заборонено');
    fixture.componentInstance.load(); http.expectOne(r => r.url === '/api/admin/audit-log').flush(null, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable(); expect(auth.session()).toBeNull(); expect(fixture.componentInstance.result()).toBeNull();
  });
});
