import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Dashboard } from './dashboard';
import { AdminDashboard } from '../appointment-details/admin-appointment-api';
import { ManualContactDialog } from '../manual-contact-dialog/manual-contact-dialog';
import { By } from '@angular/platform-browser';
import { vi } from 'vitest';

const item = { id: 'one', customerName: 'Клієнт', make: 'Тест', model: 'Авто', status: 'Scheduled' as const,
  inspectionStartUtc: '2026-07-01T09:00:00Z', inspectionStartLocal: '2026-07-01T12:00:00+03:00', occurredAtUtc: '2026-01-01T09:00:00Z' };
const task = { appointmentId: 'one', customerName: 'Клієнт', make: 'Тест', model: 'Авто', reason: 'Agreement' as const, triggeredAtUtc: '2026-01-01T09:00:00Z' };
const dashboard: AdminDashboard = { counts: { awaitingInspection: 5, scheduled: 2, inProgress: 3, awaitingPayment: 4 }, upcomingInspections: [item], newAppointments: [item], cancellations: [item], contactTasks: [task] };
const details = { ...item, customerPhone: '+380000000001', version: 41, manualContacts: [], history: [], repairPlan: null, assignments: null, participants: null };

describe('Dashboard', () => {
  let http: HttpTestingController;
  beforeEach(() => { TestBed.configureTestingModule({ imports: [Dashboard], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => http.verify());
  function create(data = dashboard) {
    const fixture = TestBed.createComponent(Dashboard); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Завантажуємо огляд');
    const capacity = fixture.nativeElement.querySelector('.capacity-card') as HTMLElement;
    expect(capacity.getAttribute('aria-busy')).toBe('true');
    expect(capacity.querySelector('[role="status"]')?.textContent).toContain('Завантажуємо зайнятість');
    http.expectOne('/api/admin/dashboard').flush(data);
    const day = http.expectOne(r => r.url === '/api/admin/inspection-calendar');
    const date = day.request.params.get('date');
    expect(date).toBe(new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date()));
    day.flush([{ ...item, status: 'AwaitingInspection' }, { ...item, id: 'finished', status: 'Completed' }]);
    const slots = http.expectOne(r => r.url === '/api/inspection-slots');
    expect(slots.request.params.get('date')).toBe(date);
    slots.flush({ date, slots: [{ startUtc: '2026-07-01T08:00:00Z', endUtc: '2026-07-01T08:30:00Z' }] });
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 1, days: [] }); fixture.detectChanges();
    http.expectOne('/api/admin/repair-planning').flush({ conflicts: [], earlyOpportunity: null, overdue: [], pauseOffers: [], pauseBufferDays: 2 }); fixture.detectChanges();
    for (const dialog of fixture.nativeElement.querySelectorAll('dialog') as NodeListOf<HTMLDialogElement>) { dialog.showModal = vi.fn(); dialog.close = vi.fn(); }
    return fixture;
  }
  it('loads one real dashboard, renders all four counts, events, Kyiv times and protected links without financial fields', () => {
    const fixture = create(); const element = fixture.nativeElement as HTMLElement;
    const numbers = [...element.querySelectorAll('.summary-grid strong')].map(node => node.textContent?.trim());
    expect(numbers).toEqual(['5', '2', '3', '4']);
    expect([...element.querySelectorAll<HTMLAnchorElement>('.summary-grid a')].map(link => link.getAttribute('href'))).toEqual([
      '/admin/appointments?status=AwaitingInspection&onlyUninspected=true', '/admin/appointments?status=Scheduled',
      '/admin/appointments?status=InProgress', '/admin/appointments?status=AwaitingPayment',
    ]);
    for (const text of ['Огляди сьогодні', 'Останні записи', 'Скасування', 'Зв’язок із клієнтами', 'Клієнт', 'Тест Авто', '12:00', '11:00']) expect(element.textContent).toContain(text);
    for (const url of ['/admin/appointments/one', '/admin/inspection-calendar', '/admin/appointments/new']) expect(element.querySelector(`a[href="${url}"]`)).not.toBeNull();
    expect(element.textContent).not.toMatch(/фінанс|прибут|витрат|аудит/i);
    http.expectNone('/api/admin/dashboard');
  });
  it('shows the total awaiting inspection separately from today and updates the today count with the list', () => {
    const fixture = create(); const component = fixture.componentInstance;
    const heading = () => fixture.nativeElement.querySelector('#upcoming-title').textContent.replace(/\s+/g, ' ').trim();
    expect(fixture.nativeElement.querySelector('.summary-grid a').textContent).toContain('Очікують огляду');
    expect(heading()).toBe('Огляди сьогодні · 1');
    expect(fixture.nativeElement.querySelectorAll('.inspection-entry')).toHaveLength(1);
    component.loadToday(); fixture.detectChanges();
    expect(heading()).toBe('Огляди сьогодні');
    http.expectOne(r => r.url === '/api/admin/inspection-calendar').flush([{ ...item, status: 'Scheduled' }]);
    http.expectOne(r => r.url === '/api/inspection-slots').flush({ slots: [] }); fixture.detectChanges();
    expect(heading()).toBe('Огляди сьогодні · 0');
    expect(fixture.nativeElement.querySelectorAll('.inspection-entry')).toHaveLength(0);
    expect(fixture.nativeElement.querySelector('.summary-grid strong').textContent.trim()).toBe('5');
    component.loadToday();
    http.expectOne(r => r.url === '/api/admin/inspection-calendar').flush(null, { status: 500, statusText: 'Error' });
    http.expectOne(r => r.url === '/api/inspection-slots').flush({ slots: [] }); fixture.detectChanges();
    expect(heading()).toBe('Огляди сьогодні');
    expect(fixture.nativeElement.querySelector('.inspections-panel [role="alert"]').textContent).toContain('Не вдалося завантажити');
    expect(fixture.nativeElement.querySelector('.summary-grid strong').textContent.trim()).toBe('5');
  });
  it('renders truthful empty states for every event list', () => {
    const fixture = create({ ...dashboard, upcomingInspections: [], newAppointments: [], cancellations: [], contactTasks: [] });
    fixture.componentInstance.inspections.set([]); fixture.detectChanges();
    for (const text of ['Сьогодні немає замовлень', 'Нових записів немає', 'Скасувань немає', 'Наразі немає завдань']) expect(fixture.nativeElement.textContent).toContain(text);
  });
  it('shows only three entries per panel and identifies more contact tasks without a misleading total', () => {
    const entries = Array.from({ length: 5 }, (_, i) => ({ ...item, id: `order-${i}` }));
    const tasks = entries.map(entry => ({ ...task, appointmentId: entry.id }));
    const fixture = create({ ...dashboard, upcomingInspections: entries, newAppointments: entries, cancellations: entries, contactTasks: tasks });
    for (const id of ['contacts-title', 'new-title', 'cancel-title'])
      expect(fixture.nativeElement.querySelectorAll(`section[aria-labelledby="${id}"] li.entry`)).toHaveLength(3);
    const contactPanel = fixture.nativeElement.querySelector('section[aria-labelledby="contacts-title"]');
    expect(contactPanel.querySelector('.count')).toBeNull();
    expect(contactPanel.querySelector('nav[aria-label="Сторінки завдань зв’язку"]')).not.toBeNull();
  });
  it('pages and retries independently without losing the visible page', () => {
    const entries = Array.from({ length: 4 }, (_, i) => ({ ...item, id: `order-${i}` }));
    const fixture = create({ ...dashboard, newAppointments: entries }); const component = fixture.componentInstance;
    component.loadItems('new', 3);
    let request = http.expectOne(r => r.url === '/api/admin/dashboard/items/new');
    expect(request.request.params.get('offset')).toBe('3'); expect(request.request.params.get('limit')).toBe('3');
    request.flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(component.recent().items.map(x => x.id)).toEqual(['order-0', 'order-1', 'order-2']);
    expect(fixture.nativeElement.querySelector('section[aria-labelledby="new-title"] [role="alert"]').textContent).toContain('Не вдалося');
    component.loadItems('new', component.recent().retryOffset);
    request = http.expectOne(r => r.url === '/api/admin/dashboard/items/new');
    request.flush({ items: [entries[3]], offset: 3, hasMore: false }); fixture.detectChanges();
    expect(component.recent().items.map(x => x.id)).toEqual(['order-3']);
    expect(component.recent().hasMore).toBe(false); expect(component.upcoming().items).toEqual(dashboard.upcomingInspections);
  });
  it('ignores a stale page after overview refresh and resets contact paging after recording', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.loadContacts(3);
    const stale = http.expectOne(r => r.url === '/api/admin/dashboard/contacts');
    component.contactRecorded(); http.expectOne('/api/admin/dashboard').flush({ ...dashboard, contactTasks: [] });
    stale.flush({ items: [task], offset: 3, hasMore: false });
    expect(component.contacts().items).toEqual([]); expect(component.contacts().offset).toBe(0);
  });
  it('renders separate cancellation events for the same appointment', () => {
    const fixture = create({ ...dashboard, cancellations: [{ ...item, eventId: 'event-a' }, { ...item, eventId: 'event-b' }] });
    expect(fixture.nativeElement.querySelectorAll('section[aria-labelledby="cancel-title"] li.entry')).toHaveLength(2);
  });
  it('shows compact Kyiv cancellation dates while retaining the full date and year', () => {
    const fixture = create(); const element = fixture.nativeElement as HTMLElement;
    const cancellation = element.querySelector('section[aria-labelledby="cancel-title"] time')!;
    expect(cancellation.textContent?.trim()).toBe('01.01 · 11:00');
    expect(cancellation.getAttribute('datetime')).toBe(item.occurredAtUtc);
    expect(cancellation.getAttribute('aria-label')).toContain('2026');
    expect(cancellation.getAttribute('title')).toContain('2026');
    expect(element.querySelector('section[aria-labelledby="new-title"] time')?.textContent).toContain('2026');
    expect(fixture.componentInstance.formatCancellation('2026-12-31T22:30:00Z')).toBe('01.01 · 00:30');
    expect(fixture.componentInstance.formatCancellation('2026-10-25T00:30:00Z')).toContain('UTC+03:00');
    expect(fixture.componentInstance.formatCancellation('2026-10-25T01:30:00Z')).toContain('UTC+02:00');
  });
  it('counts today awaiting inspections, filters other statuses and displays available slots', () => {
    const fixture = create(); const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('#upcoming-title')?.textContent).toContain('· 1');
    expect(element.querySelectorAll('.inspection-entry')).toHaveLength(1);
    expect(element.querySelector('.free-slots')?.textContent).toContain('11:00');
    expect(element.querySelector('.inspection-entry')?.textContent).toContain('12:00');
  });
  it('groups adjacent free inspection starts without bridging an occupied slot', () => {
    const fixture = create();
    fixture.componentInstance.slots.set([
      { startUtc: '2026-07-01T06:00:00Z', endUtc: '2026-07-01T06:30:00Z' },
      { startUtc: '2026-07-01T06:30:00Z', endUtc: '2026-07-01T07:00:00Z' },
      { startUtc: '2026-07-01T07:30:00Z', endUtc: '2026-07-01T08:00:00Z' },
    ]); fixture.detectChanges();
    const text = fixture.nativeElement.querySelector('.free-slots').textContent;
    expect(text).toContain('09:00 – 09:30');
    expect(text).toContain('10:30');
    expect(text).not.toContain('09:00 – 10:30');
  });
  it('keeps order links, event times and per-customer contact actions in compact rows', () => {
    const fixture = create(); const element = fixture.nativeElement as HTMLElement;
    const inspection = element.querySelector('.inspection-entry')!;
    expect(inspection.querySelector('time')?.getAttribute('datetime')).toBe(item.inspectionStartUtc);
    expect(inspection.querySelector('a')?.getAttribute('href')).toBe('/admin/appointments/one');
    expect(inspection.querySelector('p')).toBeNull();
    const contact = element.querySelector('.contact-entry')!;
    expect(contact.textContent).toContain('Узгодження ремонту');
    expect(contact.querySelector('a')?.getAttribute('href')).toBe('/admin/appointments/one');
    expect(contact.querySelector('button')?.getAttribute('aria-label')).toContain('Клієнт');
    for (const row of element.querySelectorAll('.event-entry')) {
      expect(row.querySelector('a')?.getAttribute('href')).toBe('/admin/appointments/one');
      expect(row.querySelector('time')?.getAttribute('datetime')).toBe(item.occurredAtUtc);
      expect(row.querySelector('p')).toBeNull();
    }
  });
  it('counts every waiting inspection for the day rather than a three-item preview', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.loadToday();
    const entries = Array.from({ length: 5 }, (_, i) => ({ ...item, id: `today-${i}`, status: 'AwaitingInspection' }));
    http.expectOne(r => r.url === '/api/admin/inspection-calendar').flush(entries);
    http.expectOne(r => r.url === '/api/inspection-slots').flush({ date: component.today(), slots: [] }); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#upcoming-title').textContent).toContain('· 5');
    expect(fixture.nativeElement.querySelectorAll('.inspection-entry')).toHaveLength(5);
  });
  it('reports inspection and slot failures separately and reloads the correct day', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.loadToday();
    http.expectOne(r => r.url === '/api/admin/inspection-calendar').flush(null, { status: 500, statusText: 'Error' });
    http.expectOne(r => r.url === '/api/inspection-slots').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#upcoming-title').textContent.trim()).toBe('Огляди сьогодні');
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити огляди');
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити вільний час');
    component.loadToday(); http.expectOne(r => r.url === '/api/admin/inspection-calendar').flush([]);
    http.expectOne(r => r.url === '/api/inspection-slots').flush({ date: component.today(), slots: [] }); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('#upcoming-title').textContent).toContain('· 0');
    expect(fixture.nativeElement.textContent).toContain('на сьогодні немає');
  });
  it('shows actual and free workplaces separately from planned load', () => {
    const fixture = create(); const card = fixture.nativeElement.querySelector('.capacity-card') as HTMLElement;
    expect(card.querySelector('a')?.textContent).toContain('1 / 3 · Вільно 2');
    expect(card.textContent).toContain('паузи без звільнення місця');
    expect(card.textContent).toContain('Планова зайнятість');
    expect(card.querySelector('a')?.getAttribute('href')).toBe('/admin/prices?tab=workplaces');
  });
  it('shows unconfigured capacity and reports overcapacity without negative free places', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.loadCapacity(); http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: null, inProgress: 2, days: [] }); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.capacity-card').textContent).toContain('2 / — · Не налаштовано');
    component.loadCapacity(); http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 1, inProgress: 3, days: [] }); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.capacity-card [role="alert"]').textContent).toContain('3 / 1 · Перевищено');
  });
  it('reports capacity errors independently of the overview and retries', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.loadCapacity(); http.expectOne(r => r.url === '/api/admin/repair-capacity').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.capacity-card [role="alert"]').textContent).toContain('Не вдалося завантажити');
    expect(fixture.nativeElement.textContent).toContain('Огляди сьогодні');
    (fixture.nativeElement.querySelector('.capacity-card button') as HTMLButtonElement).click();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 2, inProgress: 0, days: [] }); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.capacity-card').textContent).toContain('0 / 2 · Вільно 2');
  });
  it('records the selected manual contact once and reloads authoritative tasks after success', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.markContact(task);
    http.expectOne('/api/appointments/one').flush(details);
    const dialog = fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog;
    dialog.confirm(); dialog.confirm();
    http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/admin/appointments/one/manual-contact');
    expect(request.request.body).toEqual({ reason: 'Agreement', version: 41, customerPhone: details.customerPhone, customerName: details.customerName });
    expect(component.data()?.contactTasks).toEqual([task]);
    request.flush(null);
    http.expectOne('/api/admin/dashboard').flush({ ...dashboard, contactTasks: [] }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Ручний контакт відмічено');
    expect(component.data()?.contactTasks).toEqual([]);
    http.expectNone('/api/admin/dashboard');
  });
  it('keeps a schedule conflict task after contact and links to rescheduling', () => {
    const conflict = { ...task, reason: 'ScheduleConflictOrReschedule' as const };
    const fixture = create({ ...dashboard, contactTasks: [conflict] });
    fixture.componentInstance.markContact(conflict);
    http.expectOne('/api/appointments/one').flush({ ...details, status: 'AwaitingInspection', needsReschedule: true, inspectionPerformed: false }); fixture.detectChanges();
    const dialog = fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog;
    const view = Array.from(fixture.nativeElement.querySelectorAll('app-manual-contact-dialog dialog') as NodeListOf<HTMLElement>).at(-1)!;
    expect(view.textContent).toContain('Поточний час огляду');
    expect(view.querySelector('a[href*="action=reschedule"]')).not.toBeNull();
    dialog.confirm(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/appointments/one/manual-contact').flush(null);
    http.expectOne('/api/admin/dashboard').flush({ ...dashboard, contactTasks: [conflict] }); fixture.detectChanges();
    expect(fixture.componentInstance.data()?.contactTasks).toEqual([conflict]);
  });
  it('shows the repair conflict, prior contact and link while the task remains open', () => {
    const conflict = { ...task, reason: 'RepairDateConflict' as const };
    const fixture = create({ ...dashboard, contactTasks: [conflict] });
    fixture.componentInstance.markContact(conflict);
    const repairPlan = { agreedPriceExact: '100', currency: 'UAH', plannedStartUtc: '2026-12-17T22:00:00Z', estimatedFinishUtc: '2026-12-19T22:00:00Z', calendarDatesOnly: true };
    http.expectOne('/api/appointments/one').flush({ ...details, dateConflict: true, alternativeStart: '2026-12-22', repairPlan, manualContacts: [{ reason: 'RepairDateConflict', actorName: 'Оператор', recordedAtUtc: '2026-12-01T10:00:00Z' }] }); fixture.detectChanges();
    const dialog = fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog;
    const view = Array.from(fixture.nativeElement.querySelectorAll('app-manual-contact-dialog dialog') as NodeListOf<HTMLElement>).at(-1)!;
    expect(view.textContent).toContain('Тривалість: 3'); expect(view.textContent).toContain('22.12.2026');
    expect(view.textContent).toContain('Оператор'); expect(view.querySelector('a[href*="action=repair-reschedule"]')).not.toBeNull();
    dialog.confirm(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/appointments/one/manual-contact').flush(null);
    http.expectOne('/api/admin/dashboard').flush({ ...dashboard, contactTasks: [conflict] });
    expect(fixture.componentInstance.data()?.contactTasks).toEqual([conflict]);
  });
  it('retains a task on save failure and reports forbidden or failed loads with retry', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.markContact(task); http.expectOne('/api/appointments/one').flush(details);
    (fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog).confirm(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/appointments/one/manual-contact').flush(null, { status: 403, statusText: 'Forbidden' });
    expect((fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog).error()).toContain('Не вдалося'); expect(component.data()?.contactTasks).toEqual([task]);
    component.reload(); http.expectOne('/api/admin/dashboard').flush(null, { status: 403, statusText: 'Forbidden' }); fixture.detectChanges();
    expect(component.data()).toBeNull(); expect(fixture.nativeElement.textContent).toContain('Доступ до панелі заборонено');
    component.reload(); http.expectOne('/api/admin/dashboard').flush(null, { status: 500, statusText: 'Error' });
    expect(component.error()).toContain('Не вдалося завантажити');
    component.reload(); http.expectOne('/api/admin/dashboard').flush(dashboard); expect(component.error()).toBe('');
  });
  it('keeps the task and reports a stale snapshot without retrying contact', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.markContact(task); http.expectOne('/api/appointments/one').flush(details);
    const dialog = fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog;
    dialog.confirm(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/appointments/one/manual-contact').flush(null, { status: 409, statusText: 'Conflict' });
    expect(dialog.error()).toContain('змінилися');
    expect(dialog.message()).toBe('');
    expect(component.notice()).toBe('');
    expect(component.data()?.contactTasks).toEqual([task]);
    http.expectNone('/api/admin/appointments/one/manual-contact');
  });
  it('closing a contact dialog never records contact', () => {
    const fixture = create(); fixture.componentInstance.markContact(task);
    http.expectOne('/api/appointments/one').flush(details);
    const dialog = fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog;
    dialog.close(); dialog.closed();
    expect(fixture.componentInstance.data()?.contactTasks).toEqual([task]);
    http.expectNone('/api/auth/antiforgery');
  });
  it('blocks a task when the current order or customer no longer matches', () => {
    const fixture = create(); fixture.componentInstance.markContact(task);
    http.expectOne('/api/appointments/one').flush({ ...details, status: 'InProgress' }); fixture.detectChanges();
    const dialog = fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog;
    expect(dialog.error()).toContain('Стан замовлення змінився');
    dialog.confirm(); http.expectNone('/api/auth/antiforgery');
    dialog.closed(); fixture.componentInstance.markContact(task);
    http.expectOne('/api/appointments/one').flush({ ...details, customerName: 'Інший клієнт' });
    expect(dialog.error()).toContain('Дані клієнта');
    dialog.confirm(); http.expectNone('/api/auth/antiforgery');
  });
  it('opens an existing guest plan-change task for a paused repair', () => {
    const fixture = create();
    fixture.componentInstance.markContact(task);
    http.expectOne('/api/appointments/one').flush({ ...details, status: 'Paused', isGuest: true });
    const dialog = fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog;
    expect(dialog.canRecord()).toBe(true);
    expect(dialog.message()).toContain('Пропонуємо обговорити подальші роботи');
    http.expectNone('/api/auth/antiforgery');
  });
  it('does not offer a contact confirmation without a customer phone', () => {
    const fixture = create(); fixture.componentInstance.markContact(task);
    http.expectOne('/api/appointments/one').flush({ ...details, customerPhone: '' });
    const dialog = fixture.debugElement.queryAll(By.directive(ManualContactDialog)).at(-1)!.componentInstance as ManualContactDialog;
    expect(dialog.error()).toContain('Телефон недоступний');
    expect(dialog.item()).toBeNull(); dialog.confirm();
    http.expectNone('/api/auth/antiforgery');
  });
});
