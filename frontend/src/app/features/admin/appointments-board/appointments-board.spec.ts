import { CdkDrag, CdkDropList } from '@angular/cdk/drag-drop';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { AppointmentStatus } from '../../appointments/appointments-api';
import { AdminBoardCard } from '../appointment-details/admin-appointment-api';
import { AppointmentsBoard } from './appointments-board';
import { BoardSnapshot, BoardState } from './board-state';
import { AuthService } from '../../../core/auth';

const statuses: AppointmentStatus[] = ['AwaitingInspection', 'Scheduled', 'InProgress', 'AwaitingPayment', 'Completed', 'Cancelled'];
const card = (status: AppointmentStatus, id: string = status): AdminBoardCard => ({ id, customerName: 'Клієнт', make: 'Марка', model: 'Авто', vin: '1HGCM82633A123456', registrationNumber: 'TEST-42', inspectionStartUtc: '2026-01-01T10:00:00Z', inspectionStartLocal: '2026-01-01T12:00:00+02:00', status, repairPlan: null, version: 42 });

describe('administrative board', () => {
  let http: HttpTestingController;
  beforeEach(() => { TestBed.configureTestingModule({ imports: [AppointmentsBoard], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => { for (const request of http.match(r => r.url === '/api/admin/repair-capacity')) request.flush({ workplaces: 3, inProgress: 0, days: [] }); http.verify(); vi.restoreAllMocks(); });
  function flushPages(cards: AdminBoardCard[] = [], total = 0) {
    for (const request of http.match(r => r.url === '/api/admin/repair-capacity')) request.flush({ workplaces: 3, inProgress: 0, days: [] });
    const requests = http.match(r => r.url === '/api/admin/appointments');
    expect(requests.length).toBeGreaterThan(0);
    for (const request of requests) {
      const status = request.request.params.get('status') as AppointmentStatus;
      const page = Number(request.request.params.get('page'));
      const pageSize = Number(request.request.params.get('pageSize'));
      const items = cards.filter(c => c.status === status || (status === 'InProgress' && request.request.params.get('includePaused') === 'true' && c.status === 'Paused'));
      request.flush({ items, page, pageSize, total: Math.max(total, items.length) });
    }
    return requests;
  }
  function create(cards: AdminBoardCard[] = [], total = 0) {
    const fixture = TestBed.createComponent(AppointmentsBoard); fixture.detectChanges(); flushPages(cards, total); fixture.detectChanges();
    (fixture.nativeElement.querySelector('dialog[aria-labelledby="board-transition-title"]') as HTMLDialogElement).showModal = vi.fn();
    const rollback = fixture.nativeElement.querySelector('dialog[aria-labelledby="rollback-title"]') as HTMLDialogElement;
    rollback.showModal = vi.fn();
    rollback.close = vi.fn(() => rollback.dispatchEvent(new Event('close')));
    return fixture;
  }
  function drop(component: AppointmentsBoard, item: AdminBoardCard, from: AppointmentStatus, to: AppointmentStatus) {
    const columns = component.columns();
    const source = { data: columns.find(c => c.status === from)! } as CdkDropList;
    const target = { data: columns.find(c => c.status === to)! } as CdkDropList;
    const drag = { data: item } as CdkDrag<AdminBoardCard>;
    component.dropped({ previousContainer: source, container: target, item: drag, isPointerOverContainer: true } as unknown as Parameters<AppointmentsBoard['dropped']>[0]);
  }

  it('loads separate status pages and offers view-only menus on terminal cards', () => {
    const ready = { ...card('Scheduled'), repairPlan: { agreedPriceExact: '200', currency: 'UAH', plannedStartUtc: '2026-01-01T10:00:00Z', estimatedFinishUtc: '2026-01-02T10:00:00Z' } };
    const fixture = create([ready, card('Completed'), card('Cancelled')]);
    expect(fixture.componentInstance.columns().map(c => c.status)).toEqual(statuses);
    const text = fixture.nativeElement.textContent as string;
    for (const s of ['Очікує огляду', 'Заплановано', 'У роботі', 'Очікує оплати', 'Завершено', 'Скасовано', 'Клієнт', 'TEST-42', '₴', '01.01.2026']) expect(text).toContain(s);
    expect(text).not.toContain('12:00');
    for (const status of ['Completed', 'Cancelled']) {
      const article = fixture.nativeElement.querySelector(`[data-card-id="${status}"]`) as HTMLElement;
      expect(article.querySelector('button')).toBeNull();
      const menu = article.querySelector('details')!;
      expect(menu.querySelector('a')?.textContent).toContain('Перегляд');
      expect(menu.querySelector('a')?.getAttribute('href')).toBe(`/admin/appointments/${status}`);
    }
  });

  it('shows the server forecast and expected return for a paused order', () => {
    const paused = { ...card('Paused'), pauseExpectedReturn: '2026-12-20', repairPlan: { agreedPriceExact: '200', currency: 'UAH', plannedStartUtc: '2026-12-10T22:00:00Z', estimatedFinishUtc: '2026-12-15T22:00:00Z', calendarDatesOnly: true, forecastFinishUtc: '2026-12-21T22:00:00Z', forecastCalendarDatesOnly: true } };
    const fixture = create([paused]); const text = (fixture.nativeElement.querySelector('[data-card-id="Paused"]') as HTMLElement).textContent!;
    expect(text).toContain('22.12.2026'); expect(text).toContain('Призупинено до 20.12'); expect(text).not.toContain('16.12.2026');
    expect(fixture.nativeElement.querySelector('.paused-label').getAttribute('title')).toBe('Призупинено до 20.12.2026');
  });

  it('offers actions for the current stage and marks excess occupancy', () => {
    const fixture = create([card('Scheduled'), { ...card('InProgress'), isOverCapacity: true }, card('Paused'), card('AwaitingPayment'), card('Completed')]);
    const menu = (id: string) => (fixture.nativeElement.querySelector(`[data-card-id="${id}"] .card-menu__items`) as HTMLElement).textContent!;
    expect(menu('Scheduled')).toContain('Змінити вартість або терміни');
    expect(menu('Scheduled')).toContain('Виправити етап');
    expect(menu('InProgress')).toContain('Затримка ремонту');
    expect(menu('InProgress')).toContain('Призупинити ремонт');
    expect(menu('Paused')).toContain('Затримка ремонту');
    expect(menu('Paused')).not.toContain('Призупинити ремонт');
    expect(menu('AwaitingPayment')).not.toContain('Скасувати');
    expect(menu('AwaitingPayment')).toContain('Виправити етап');
    expect(menu('Completed').trim()).toBe('Перегляд');
    expect(fixture.nativeElement.querySelector('[data-card-id="InProgress"]').textContent).toContain('Понад ліміт місць');
  });

  it('shows the column count including paused orders over physical capacity', () => {
    const fixture = create([card('InProgress'), card('Paused')]);
    const badge = fixture.nativeElement.querySelector('#column-InProgress + span') as HTMLElement;
    expect(badge.textContent).toContain('2 / 3');
    expect(badge.getAttribute('aria-label')).toContain('Замовлень у колонці: 2');
  });

  it('does not invent capacity when it is unset or unavailable', () => {
    const fixture = create([card('Paused')]);
    const badge = () => fixture.nativeElement.querySelector('#column-InProgress + span') as HTMLElement;
    fixture.componentInstance.reload();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: null, inProgress: 0, days: [] });
    flushPages([card('Paused')]); fixture.detectChanges();
    expect(badge().textContent).toContain('1 / —');
    expect(badge().getAttribute('aria-label')).toContain('не налаштовано');
    fixture.componentInstance.reload();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush(null, { status: 500, statusText: 'Error' });
    flushPages([card('Paused')]); fixture.detectChanges();
    expect(badge().textContent).toContain('1 / —');
    expect(badge().getAttribute('aria-label')).toContain('Не вдалося завантажити');
  });

  it('keeps the current cards visible and disables actions while reloading', () => {
    const fixture = create([card('InProgress')]);
    fixture.componentInstance.reload(); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-card-id="InProgress"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('[data-status="InProgress"]').hasAttribute('inert')).toBe(true);
    flushPages([card('InProgress')]); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-status="InProgress"]').hasAttribute('inert')).toBe(false);
  });

  it('keeps stale cards disabled after refresh failure until a successful retry', () => {
    const fixture = create([card('InProgress')]);
    fixture.componentInstance.reload();
    const requests = http.match(r => r.url === '/api/admin/appointments');
    requests[0].flush(null, { status: 500, statusText: 'Error' });
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-card-id="InProgress"]')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('[data-status="InProgress"]').hasAttribute('inert')).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('дані можуть бути неактуальними');
    fixture.componentInstance.reload(); flushPages([card('InProgress')]); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[data-status="InProgress"]').hasAttribute('inert')).toBe(false);
  });

  it('explains a paused order conflict on the actual date with a shortage', () => {
    const fixture = create([{ ...card('Paused'), dateConflict: true, conflictDate: '2026-12-27' }]);
    expect(fixture.nativeElement.querySelector('[data-card-id="Paused"]').textContent).toContain('Нестача місць: 27.12.2026');
  });

  it('uses the appropriate interval for each status and hides cancelled terms', () => {
    const plan = { agreedPriceExact: '200', currency: 'UAH', plannedStartUtc: '2026-12-20T22:00:00Z', estimatedFinishUtc: '2026-12-24T22:00:00Z', calendarDatesOnly: true, forecastFinishUtc: '2026-12-29T22:00:00Z', forecastCalendarDatesOnly: true };
    const rows = [
      { ...card('Scheduled'), repairPlan: plan },
      { ...card('InProgress'), repairPlan: plan, actualRepairStartedOn: '2026-12-19', isOverdue: true },
      { ...card('Paused'), repairPlan: plan, actualRepairStartedOn: null, pauseExpectedReturn: '2026-12-30' },
      { ...card('AwaitingPayment'), repairPlan: plan, actualRepairStartedOn: '2026-12-19', actualRepairFinishedOn: '2026-12-23', repairTerminated: true },
      { ...card('Completed'), repairPlan: plan, actualRepairStartedOn: null, actualRepairFinishedOn: null },
      { ...card('Cancelled'), repairPlan: plan, repairTerminated: true, dateConflict: true, needsReschedule: true },
    ];
    const fixture = create(rows);
    const text = (id: string) => (fixture.nativeElement.querySelector(`[data-card-id="${id}"]`) as HTMLElement).textContent!;
    expect(text('Scheduled')).toContain('21.12.2026 — 30.12.2026');
    expect(text('InProgress')).toContain('19.12.2026 — 30.12.2026'); expect(text('InProgress')).toContain('Прострочено');
    expect(text('Paused')).toContain('Дата невідома — 30.12.2026'); expect(text('Paused')).toContain('Призупинено до 30.12');
    expect(text('AwaitingPayment')).toContain('19.12.2026 — 23.12.2026'); expect(text('AwaitingPayment')).toContain('Ремонт припинено'); expect(text('AwaitingPayment')).not.toContain('30.12.2026');
    expect(text('Completed')).toContain('Дата невідома — Дата невідома'); expect(text('Completed')).not.toContain('30.12.2026');
    expect(text('Cancelled')).not.toContain('₴'); expect(text('Cancelled')).not.toContain('2026'); expect(text('Cancelled')).not.toContain('Ремонт припинено');
  });

  it('shows the agreed start and nearest option for every scheduled conflict', () => {
    const plan = { agreedPriceExact: '200', currency: 'UAH', plannedStartUtc: '2026-12-17T22:00:00Z', estimatedFinishUtc: '2026-12-19T22:00:00Z', calendarDatesOnly: true };
    const first = { ...card('Scheduled', 'first'), repairPlan: plan, dateConflict: true, alternativeStart: '2026-12-22' };
    const second = { ...card('Scheduled', 'second'), repairPlan: plan, dateConflict: true, alternativeStart: null };
    const fixture = create([first, second]);
    const one = fixture.nativeElement.querySelector('[data-card-id="first"]') as HTMLElement;
    const two = fixture.nativeElement.querySelector('[data-card-id="second"]') as HTMLElement;
    expect(one.classList.contains('card--date-conflict')).toBe(true);
    expect(one.textContent).toContain('18.12.2026 — 20.12.2026'); expect(one.textContent).toContain('22.12.2026');
    expect(two.textContent).toContain('Вільного варіанта немає');
  });

  it('defaults each column to ten and offers five page sizes', () => {
    const fixture = TestBed.createComponent(AppointmentsBoard); fixture.detectChanges();
    const initial = flushPages(); fixture.detectChanges();
    expect(initial).toHaveLength(statuses.length);
    expect(initial.every(request => request.request.params.get('pageSize') === '10')).toBe(true);
    const select = fixture.nativeElement.querySelector('#page-size') as HTMLSelectElement;
    expect([...select.options].map(option => option.textContent)).toEqual(['5', '10', '15', '20', '25']);
    for (const size of [15, 20]) {
      fixture.componentInstance.filterForm.patchValue({ pageSize: size }); fixture.componentInstance.applyFilters();
      const requests = flushPages();
      expect(requests).toHaveLength(statuses.length);
      expect(requests.every(request => request.request.params.get('pageSize') === String(size))).toBe(true);
    }
  });

  it('marks a completed inspection without changing its column or sort position', () => {
    const waiting = card('AwaitingInspection', 'waiting');
    const fixture = create([waiting]);
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="inspection-dialog-title"]') as HTMLDialogElement;
    dialog.showModal = vi.fn(); dialog.close = vi.fn(() => dialog.dispatchEvent(new Event('close')));
    fixture.componentInstance.openInspection(waiting);
    expect(dialog.showModal).toHaveBeenCalledOnce();
    fixture.componentInstance.confirmInspection();
    http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/admin/appointments/waiting/inspection-performed');
    expect(request.request.body).toEqual({ version: 42 });
    request.flush(null);
    const inspected = { ...waiting, inspectionPerformed: true };
    const pages = flushPages([inspected]); fixture.detectChanges();
    expect(pages.find(p => p.request.params.get('status') === 'AwaitingInspection')?.request.params.get('sort')).toBe('inspection');
    const article = fixture.nativeElement.querySelector('[data-card-id="waiting"]') as HTMLElement;
    expect(article.textContent).toContain('Очікує погодження');
    const move = Array.from(article.querySelectorAll<HTMLButtonElement>('.card-menu button')).find(button => button.textContent?.includes('Перенести огляд'));
    expect(move?.disabled).toBe(true);
    expect(article.querySelector('.card-menu')?.textContent).toContain('Скасувати очікування погодження');
    fixture.componentInstance.openInspection(inspected); fixture.componentInstance.confirmInspection();
    http.expectOne('/api/auth/antiforgery').flush(null);
    const cleared = http.expectOne('/api/admin/appointments/waiting/inspection-performed/clear');
    expect(cleared.request.body).toEqual({ version: 42 });
    cleared.flush(null); flushPages([waiting]); fixture.detectChanges();
    const restoredMove = Array.from(fixture.nativeElement.querySelectorAll('[data-card-id="waiting"] .card-menu button') as NodeListOf<HTMLButtonElement>).find(button => button.textContent?.includes('Перенести огляд'));
    expect(restoredMove?.disabled).toBe(false);
  });

  it('shows a reschedule marker and opens the same order with its current version', () => {
    const waiting = { ...card('AwaitingInspection', 'waiting'), needsReschedule: true };
    const fixture = create([waiting]);
    const router = TestBed.inject(Router); const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    const article = fixture.nativeElement.querySelector('[data-card-id="waiting"]') as HTMLElement;
    expect(article.textContent).toContain('Потребує перенесення');
    const action = Array.from(article.querySelectorAll('button')).find(button => button.textContent?.includes('Перенести огляд'))!;
    action.click();
    expect(navigate).toHaveBeenCalledWith(['/admin/appointments', 'waiting'], { queryParams: { action: 'reschedule', version: 42 } });
  });

  it('opens the same order from the name and menu while retaining cancellation for active orders', () => {
    const fixture = create([card('InProgress')]);
    const article = fixture.nativeElement.querySelector('[data-card-id="InProgress"]') as HTMLElement;
    const title = article.querySelector('h3 a')!;
    const view = article.querySelector('.card-menu a')!;
    expect(view.textContent).toContain('Перегляд');
    expect(view.getAttribute('href')).toBe(title.getAttribute('href'));
    expect(article.querySelector('.card-menu button')?.textContent).toContain('Скасувати');
  });

  it('closes an open card menu on an outside pointer or Escape', () => {
    const fixture = create([card('InProgress')]);
    const menu = fixture.nativeElement.querySelector('.card-menu') as HTMLDetailsElement;
    menu.open = true;
    fixture.nativeElement.querySelector('.board-main > h1').dispatchEvent(new Event('pointerdown', { bubbles: true }));
    expect(menu.open).toBe(false);
    menu.open = true;
    const summary = menu.querySelector('summary')!; summary.focus();
    summary.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    expect(menu.open).toBe(false);
    expect(document.activeElement).toBe(summary);
  });

  it('allows drag to adjacent stages while excluding cancellation and skipped stages', () => {
    const fixture = create(); const component = fixture.componentInstance;
    for (const from of statuses) for (const to of statuses) {
      const drag = { data: card(from) } as CdkDrag<AdminBoardCard>;
      const column = { data: component.columns().find(c => c.status === to)! } as CdkDropList;
      const allowed = ['AwaitingInspection:Scheduled', 'Scheduled:AwaitingInspection', 'Scheduled:InProgress',
        'InProgress:Scheduled', 'InProgress:AwaitingPayment', 'AwaitingPayment:InProgress',
        'AwaitingPayment:Completed', 'Completed:AwaitingPayment'];
      expect(component.canEnter(drag, column)).toBe(allowed.includes(`${from}:${to}`));
    }
    drop(component, card('Scheduled'), 'Scheduled', 'Completed');
    http.expectNone('/api/auth/antiforgery');
  });

  it.each([
    { from: 'Scheduled' as const, to: 'AwaitingInspection' as const, warning: null },
    { from: 'InProgress' as const, to: 'Scheduled' as const, warning: 'Активні призначення працівників' },
    { from: 'Paused' as const, to: 'Scheduled' as const, warning: 'Поточну паузу буде завершено' },
    { from: 'AwaitingPayment' as const, to: 'InProgress' as const, warning: 'Наявність робочого місця' },
    { from: 'Completed' as const, to: 'AwaitingPayment' as const, warning: 'Замовлення та суму буде виключено зі звіту' },
  ])('confirms $from → $to with a reason and the applicable warning', ({ from, to, warning }) => {
    const item = card(from); const fixture = create([item]); const component = fixture.componentInstance;
    const source = from === 'Paused' ? 'InProgress' : from;
    drop(component, item, source, to); fixture.detectChanges();
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="rollback-title"]') as HTMLDialogElement;
    expect(dialog.showModal).toHaveBeenCalled();
    expect(dialog.textContent).toContain('Повернути замовлення на попередній етап?');
    if (warning) expect(dialog.textContent).toContain(warning);
    if (from === 'Completed') expect(dialog.textContent).toContain('Це не повертає кошти');
    expect(component.columns().find(c => c.status === source)!.items).toHaveLength(1);
    dialog.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    fixture.detectChanges(); expect(dialog.textContent).toContain('Вкажіть причину');
    http.expectNone('/api/auth/antiforgery');
    const reason = dialog.querySelector('textarea')!;
    reason.value = '  Помилковий етап  '; reason.dispatchEvent(new Event('input', { bubbles: true }));
    dialog.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne(`/api/admin/appointments/${item.id}/correct-status`);
    expect(request.request.body).toEqual({ version: 42, target: to, reason: 'Помилковий етап', confirmed: true });
    expect(component.columns().find(c => c.status === source)!.items[0].status).toBe(from);
    request.flush(null); flushPages([card(to, item.id)]); fixture.detectChanges();
    expect(component.columns().find(c => c.status === to)!.items[0].id).toBe(item.id);
    expect(dialog.close).toHaveBeenCalled();
  });

  it('cancels a backward move without changing the order', () => {
    const item = card('InProgress'); const fixture = create([item]);
    drop(fixture.componentInstance, item, 'InProgress', 'Scheduled'); fixture.detectChanges();
    const dialog = fixture.nativeElement.querySelector('dialog[aria-labelledby="rollback-title"]') as HTMLDialogElement;
    (dialog.querySelector('button[type="button"]') as HTMLButtonElement).click();
    expect(fixture.componentInstance.pendingRollback()).toBeNull();
    expect(fixture.componentInstance.columns().find(c => c.status === 'InProgress')!.items[0].id).toBe(item.id);
    http.expectNone('/api/auth/antiforgery');
  });

  it('preserves the reason and refreshes the board on a correction conflict', () => {
    const item = card('AwaitingPayment'); const fixture = create([item]); const component = fixture.componentInstance;
    drop(component, item, 'AwaitingPayment', 'InProgress'); fixture.detectChanges();
    component.rollbackReason.setValue('Потрібна доробка'); component.confirmRollback();
    http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne(`/api/admin/appointments/${item.id}/correct-status`).flush(null, { status: 409, statusText: 'Conflict' });
    flushPages([item]); fixture.detectChanges();
    expect(component.rollbackReason.value).toBe('Потрібна доробка');
    expect(component.rollbackError()).toContain('бракує місць');
    expect(component.pendingRollback()?.card.id).toBe(item.id);
    expect(component.columns().find(c => c.status === 'AwaitingPayment')!.items[0].id).toBe(item.id);
  });

  it('combines paused cards on one page, filters statuses exactly and prevents drag to payment', () => {
    const paused = card('Paused', 'paused'); const working = card('InProgress', 'working');
    const fixture = create([paused, working]); const component = fixture.componentInstance;
    const column = component.columns().find(c => c.status === 'InProgress')!;
    expect(column.total).toBe(2); expect(column.items.map(c => c.id)).toEqual(['paused', 'working']);
    expect(fixture.nativeElement.querySelector('#column-Paused')).toBeNull();
    const pausedCard = fixture.nativeElement.querySelector('[data-card-id="paused"]') as HTMLElement;
    expect(pausedCard.textContent).toContain('Призупинено'); expect(pausedCard.classList.contains('card--paused')).toBe(true);
    expect(pausedCard.textContent).not.toContain('Очікує оплати');
    const drag = { data: paused } as CdkDrag<AdminBoardCard>;
    expect(component.canEnter(drag, { data: component.columns().find(c => c.status === 'AwaitingPayment')! } as CdkDropList)).toBe(false);
    expect(component.canEnter(drag, { data: column } as CdkDropList)).toBe(true);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    component.advance(paused);
    expect(navigate).toHaveBeenCalledWith(['/admin/appointments', 'paused'], { queryParams: { action: 'resume', version: 42 } });
    const list = { data: column } as CdkDropList;
    component.dropped({ previousContainer: list, container: list, item: drag, isPointerOverContainer: true } as unknown as Parameters<AppointmentsBoard['dropped']>[0]);
    expect(navigate).toHaveBeenCalledTimes(2);
    component.filterForm.controls.status.setValue('Paused'); component.applyFilters();
    const pausedRequest = http.expectOne(r => r.url === '/api/admin/appointments');
    expect(pausedRequest.request.params.get('status')).toBe('Paused'); expect(pausedRequest.request.params.has('includePaused')).toBe(false);
    pausedRequest.flush({ items: [paused], page: 1, pageSize: 5, total: 1 });
    expect(component.columns().find(c => c.status === 'InProgress')!.items.map(c => c.id)).toEqual(['paused']);
    component.filterForm.controls.status.setValue('InProgress'); component.applyFilters();
    const workingRequest = http.expectOne(r => r.url === '/api/admin/appointments');
    expect(workingRequest.request.params.get('status')).toBe('InProgress'); expect(workingRequest.request.params.has('includePaused')).toBe(false);
    workingRequest.flush({ items: [working], page: 1, pageSize: 5, total: 1 });
    expect(component.columns().find(c => c.status === 'InProgress')!.items.map(c => c.id)).toEqual(['working']);
  });

  it('renders compact card fields and numeric Kyiv repair dates by status', () => {
    const plan = { agreedPriceExact: '200', currency: 'UAH', plannedStartUtc: '2026-01-01T10:00:00Z', estimatedFinishUtc: '2026-01-02T10:00:00Z', calendarDatesOnly: true };
    const awaiting = { ...card('AwaitingInspection', 'waiting'), registrationNumber: null };
    const scheduled = { ...card('Scheduled', 'scheduled'), repairPlan: plan };
    const paused = { ...card('Paused', 'paused'), registrationNumber: null, repairPlan: null };
    const fixture = create([awaiting, scheduled, paused]);
    const waiting = fixture.nativeElement.querySelector('[data-card-id="waiting"]') as HTMLElement;
    const planned = fixture.nativeElement.querySelector('[data-card-id="scheduled"]') as HTMLElement;
    const stopped = fixture.nativeElement.querySelector('[data-card-id="paused"]') as HTMLElement;
    expect(waiting.textContent).toContain('Огляд:'); expect(waiting.querySelector('.registration')).toBeNull();
    expect(planned.textContent).not.toContain('Огляд:'); expect(planned.textContent).toContain('01.01.2026 — 02.01.2026'); expect(planned.textContent).not.toContain('Початок:');
    expect(stopped.querySelector('.registration')).toBeNull(); expect(stopped.textContent).not.toContain('Огляд:'); expect(stopped.querySelector('.plan')).toBeNull();
    expect(Array.from(planned.children).map(item => item.className)).toEqual(['card-top', 'card-heading', 'plan', 'button button--secondary card-action']);
  });

  it('shows a registration number only when present and routes both start actions to number entry', () => {
    const missing = { ...card('Scheduled', 'missing'), registrationNumber: null };
    const present = card('Scheduled', 'present');
    const fixture = create([missing, present]); const component = fixture.componentInstance;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    expect(fixture.nativeElement.querySelector('[data-card-id="present"]').textContent).toContain('TEST-42');
    expect(fixture.nativeElement.querySelector('[data-card-id="missing"]').textContent).not.toContain('Номер:');
    component.advance(missing);
    expect(navigate).toHaveBeenCalledWith(['/admin/appointments', 'missing'], { queryParams: { action: 'start', version: 42 } });
    drop(component, missing, 'Scheduled', 'InProgress');
    expect(navigate).toHaveBeenCalledTimes(2);
    http.expectNone('/api/auth/antiforgery');
  });

  it('sends the displayed version and keeps the original card until the server responds', () => {
    const fixture = create([card('Scheduled')]); const component = fixture.componentInstance;
    drop(component, card('Scheduled'), 'Scheduled', 'InProgress');
    http.expectNone('/api/auth/antiforgery'); component.confirmAdvance();
    expect(component.columns().find(c => c.status === 'Scheduled')!.items).toHaveLength(1);
    expect(component.columns().find(c => c.status === 'InProgress')!.items).toHaveLength(0);
    http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/admin/appointments/Scheduled/transition');
    expect(request.request.body).toEqual({ version: 42, target: 'InProgress' });
    expect(component.columns().find(c => c.status === 'Scheduled')!.items).toHaveLength(1);
    request.flush(null); flushPages([card('InProgress', 'Scheduled')]); fixture.detectChanges();
    expect(component.columns().find(c => c.status === 'Scheduled')!.items).toHaveLength(0);
    expect(component.columns().find(c => c.status === 'InProgress')!.items).toHaveLength(1);
  });
  it('does not change status when confirmation is cancelled or the displayed card becomes stale', () => {
    const fixture = create([card('Scheduled')]); const component = fixture.componentInstance;
    component.advance(card('Scheduled')); expect(component.pendingTransition()?.target).toBe('InProgress');
    http.expectNone('/api/auth/antiforgery'); component.pendingTransition.set(null);
    component.confirmAdvance(); http.expectNone('/api/auth/antiforgery');
    component.advance(card('Scheduled')); component.columns.update(columns => columns.map(column => column.status === 'Scheduled'
      ? { ...column, items: [{ ...card('Scheduled'), version: 43 }] } : column));
    component.confirmAdvance(); expect(component.actionMessage()).toContain('Замовлення змінилося');
    http.expectNone('/api/auth/antiforgery'); flushPages([card('Scheduled')]);
  });

  it('reloads authoritative columns after 409 without retrying the transition', () => {
    const fixture = create([card('Scheduled')]); const component = fixture.componentInstance;
    component.advance(card('Scheduled')); component.confirmAdvance(); http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/admin/appointments/Scheduled/transition');
    request.flush(null, { status: 409, statusText: 'Conflict' });
    expect(component.actionMessage()).toContain('зайнятість місць змінилися');
    flushPages([card('InProgress', 'Scheduled')]); fixture.detectChanges();
    expect(component.columns().find(c => c.status === 'Scheduled')!.items).toHaveLength(0);
    expect(component.columns().find(c => c.status === 'InProgress')!.items[0].id).toBe('Scheduled');
    http.expectNone('/api/admin/appointments/Scheduled/transition');
  });

  it('routes drag and button actions to the same existing confirmation forms', () => {
    const fixture = create(); const component = fixture.componentInstance;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const initial = card('AwaitingInspection');
    component.advance(initial); drop(component, initial, 'AwaitingInspection', 'Scheduled');
    expect(navigate).toHaveBeenNthCalledWith(1, ['/admin/appointments', initial.id], { queryParams: { action: 'plan', version: 42 } });
    expect(navigate).toHaveBeenNthCalledWith(2, ['/admin/appointments', initial.id], { queryParams: { action: 'plan', version: 42 } });
    const payment = card('AwaitingPayment'); component.advance(payment); drop(component, payment, 'AwaitingPayment', 'Completed');
    expect(navigate).toHaveBeenNthCalledWith(3, ['/admin/appointments', payment.id], { queryParams: { action: 'complete', version: 42 } });
    expect(navigate).toHaveBeenNthCalledWith(4, ['/admin/appointments', payment.id], { queryParams: { action: 'complete', version: 42 } });
    component.cancel(card('Scheduled')); expect(navigate).toHaveBeenLastCalledWith(['/admin/appointments', 'Scheduled'], { queryParams: { action: 'cancel', version: 42 } });
    const calls = navigate.mock.calls.length; component.cancel(card('AwaitingPayment')); expect(navigate).toHaveBeenCalledTimes(calls);
  });

  it('applies server filters and independent column pagination', () => {
    const fixture = create([], 13); const component = fixture.componentInstance;
    expect((fixture.nativeElement.querySelector('#search') as HTMLInputElement).placeholder).toContain('номер авто');
    component.changePage('Scheduled', 1); const pages = http.match(r => r.url === '/api/admin/appointments');
    expect(pages).toHaveLength(statuses.length);
    for (const req of pages) { const status = req.request.params.get('status'); expect(req.request.params.get('page')).toBe(status === 'Scheduled' ? '2' : '1'); req.flush({ items: [], page: status === 'Scheduled' ? 2 : 1, pageSize: 5, total: 13 }); }
    component.filterForm.patchValue({ search: 'TEST-42', status: 'Completed', from: '2026-01-01', to: '2026-12-31', sort: 'created', direction: 'desc', pageSize: 10 });
    component.applyFilters(); const filtered = http.expectOne(r => r.url === '/api/admin/appointments');
    expect(filtered.request.params.get('status')).toBe('Completed'); expect(filtered.request.params.get('search')).toBe('TEST-42');
    expect(filtered.request.params.get('from')).toBe('2026-01-01'); expect(filtered.request.params.get('to')).toBe('2026-12-31');
    expect(filtered.request.params.get('sort')).toBe('lateststatus'); expect(filtered.request.params.get('direction')).toBe('desc'); expect(filtered.request.params.get('pageSize')).toBe('10');
    filtered.flush({ items: [card('Completed')], page: 1, pageSize: 10, total: 1 }); fixture.detectChanges();
    expect(component.columns().filter(c => c.filtered)).toHaveLength(statuses.length - 1); expect(component.columns().find(c => c.status === 'Completed')!.items).toHaveLength(1);
    component.filterForm.patchValue({ from: '2026-12-31', to: '2026-01-01' }); component.applyFilters();
    expect(component.error()).toContain('діапазон дат'); http.expectNone(r => r.url === '/api/admin/appointments');
  });

  it('requests newest status events only for completed and cancelled columns', () => {
    const fixture = create(); const component = fixture.componentInstance;
    component.filterForm.patchValue({ sort: 'created', direction: 'asc', search: 'VIN' });
    component.applyFilters();
    const pages = http.match(r => r.url === '/api/admin/appointments');
    expect(pages).toHaveLength(6);
    for (const request of pages) {
      const status = request.request.params.get('status');
      const terminal = status === 'Completed' || status === 'Cancelled';
      expect(request.request.params.get('sort')).toBe(terminal ? 'lateststatus' : 'created');
      expect(request.request.params.get('direction')).toBe(terminal ? 'desc' : 'asc');
      expect(request.request.params.get('search')).toBe('VIN');
      request.flush({ items: [], page: 1, pageSize: 5, total: 0 });
    }
  });

  it('shows an error and no stale cards when loading is forbidden', () => {
    const fixture = TestBed.createComponent(AppointmentsBoard); fixture.detectChanges();
    const requests = http.match(r => r.url === '/api/admin/appointments'); requests[0].flush(null, { status: 403, statusText: 'Forbidden' });
    fixture.detectChanges(); expect(fixture.componentInstance.error()).toContain('заборонено');
    expect(fixture.componentInstance.columns().every(c => c.items.length === 0)).toBe(true);
  });

  it('keeps remembered board state only for the same signed-in session and return from details', () => {
    const state = TestBed.inject(BoardState); const auth = TestBed.inject(AuthService);
    const snapshot: BoardSnapshot = { filter: { search: 'Тест', from: '', to: '', sort: 'inspection', direction: 'asc', pageSize: 5 }, status: '',
      draft: { search: 'Чернетка', status: '', from: '', to: '', sort: 'inspection', direction: 'asc', pageSize: 5 }, pages: { Scheduled: 2 }, scrollY: 100, scrollLeft: 40, filtersExpanded: true };
    state.save(snapshot, '/admin/appointments/one'); expect(state.take('/admin/appointments/one')).toEqual(snapshot); expect(state.take('/admin/appointments/one')).toBeNull();
    state.save(snapshot, '/admin/appointments/one'); expect(state.take('/admin/appointments/two')).toBeNull();
    state.save(snapshot, '/admin/appointments/one'); auth.invalidateSession(); expect(state.take('/admin/appointments/one')).toBeNull();
    auth.session.set({ name: 'Test', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false }); TestBed.tick();
    state.save(snapshot, '/admin/appointments/one'); auth.session.set(null); TestBed.tick();
    auth.session.set({ name: 'Test', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false }); TestBed.tick();
    expect(state.take('/admin/appointments/one')).toBeNull();
  });
});
