import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { By } from '@angular/platform-browser';
import { vi } from 'vitest';
import { ConfirmDialog } from '../../../shared/confirm-dialog/confirm-dialog';
import { ManualContactDialog } from '../manual-contact-dialog/manual-contact-dialog';
import { RepairAttention } from './repair-attention';

const order = { id: 'early', customerName: 'Клієнт', customerPhone: '+380000000000', make: 'Тест', model: 'Авто', start: '2027-01-20', finish: '2027-01-28', alternativeStart: '2027-01-01', alternativeFinish: '2027-01-09', version: 7 };
const pausedCandidate = { ...order, id: 'pause-order', model: 'Інше авто' };
const pause = { pauseId: 'pause-1', expectedReturn: '2027-01-11', candidate: pausedCandidate, bufferDays: 2 };
const overview = { conflicts: [], earlyOpportunity: order, pauseOffers: [pause], overdue: [{ ...order, id: 'late', finish: '2026-12-31' }], pauseBufferDays: 2 };
const empty = { conflicts: [], earlyOpportunity: null, pauseOffers: [], overdue: [], pauseBufferDays: 2 };

describe('RepairAttention', () => {
  let http: HttpTestingController;
  beforeEach(() => { TestBed.configureTestingModule({ imports: [RepairAttention], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => http.verify());
  function create(data: object = overview) {
    const fixture = TestBed.createComponent(RepairAttention); fixture.detectChanges();
    http.expectOne('/api/admin/repair-planning').flush(data); fixture.detectChanges();
    for (const dialog of fixture.nativeElement.querySelectorAll('dialog') as NodeListOf<HTMLDialogElement>) { dialog.showModal = vi.fn(); dialog.close = vi.fn(); }
    return fixture;
  }
  it('renders overdue first, both offers and their date ranges', () => {
    const fixture = create(); const root = fixture.nativeElement as HTMLElement;
    expect([...root.querySelectorAll('.group h3')].map(e => e.textContent?.trim())).toEqual(['Прострочені ремонти', 'Можна почати раніше', 'Можна виконати на час паузи']);
    expect(root.querySelector('.overdue')?.textContent).toContain('31.12.2026');
    expect(root.querySelector('[aria-labelledby="early-title"]')?.textContent).toContain('01.01.2027 – 09.01.2027');
    expect(root.querySelector('[aria-labelledby="pause-title"]')?.textContent).not.toContain('11.01.2027');
    expect(root.querySelector('[aria-labelledby="pause-title"]')?.textContent).toContain('Пропозиція:');
    expect(root.querySelector('.overdue')?.textContent).toContain('Клієнт');
    expect([...root.querySelectorAll('#pause-buffer option')].map(option => (option as HTMLOptionElement).value)).toEqual(Array.from({ length: 15 }, (_, i) => String(i + 1)));
    expect((root.querySelector('#pause-buffer') as HTMLSelectElement).value).toBe('2');
    expect(root.querySelector('.overdue a')?.getAttribute('href')).toBe('/admin/appointments/late');
  });
  it('persists dismissal and hides empty sections and the entire empty block', () => {
    const fixture = create(); fixture.componentInstance.keep(order, null);
    http.expectOne('/api/auth/antiforgery').flush(null);
    const request = http.expectOne('/api/admin/repair-planning/early/dismiss');
    expect(request.request.body).toMatchObject({ version: 7, pauseId: null, start: '2027-01-01' }); request.flush(null);
    http.expectOne('/api/admin/repair-planning').flush({ ...overview, earlyOpportunity: null }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Погоджений план залишено без змін');
    expect(fixture.nativeElement.querySelector('#early-title')).toBeNull();
    fixture.componentInstance.load(); http.expectOne('/api/admin/repair-planning').flush(empty); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.attention')).toBeNull();
  });
  it('saves the buffer then reloads authoritative offers', () => {
    const fixture = create(); const select = fixture.nativeElement.querySelector('select') as HTMLSelectElement;
    select.value = '1'; select.dispatchEvent(new Event('change')); fixture.detectChanges(); expect(select.disabled).toBe(true);
    http.expectOne('/api/auth/antiforgery').flush(null);
    const put = http.expectOne('/api/admin/repair-planning/pause-buffer'); expect(put.request.body).toEqual({ days: 1 }); put.flush(null);
    http.expectOne('/api/admin/repair-planning').flush({ ...overview, pauseBufferDays: 1, pauseOffers: [{ ...pause, bufferDays: 1 }] }); fixture.detectChanges();
    expect((fixture.nativeElement.querySelector('select') as HTMLSelectElement).value).toBe('1');
  });
  it('restores the buffer on save failure', () => {
    const fixture = create(); const select = fixture.nativeElement.querySelector('select') as HTMLSelectElement;
    select.value = '15'; select.dispatchEvent(new Event('change')); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/repair-planning/pause-buffer').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(select.value).toBe('2'); expect(fixture.nativeElement.querySelector('[role="alert"]').textContent).toContain('Не вдалося зберегти запас');
  });
  it('opens the existing contact dialog without recording contact', () => {
    const fixture = create(); fixture.componentInstance.call(pausedCandidate, pause);
    http.expectOne('/api/admin/repair-planning/pause/pause-1/offer').flush(pause);
    http.expectOne('/api/appointments/pause-order').flush({ ...pausedCandidate, status: 'Scheduled', manualContacts: [], history: [], repairPlan: null, assignments: null, participants: null });
    const dialog = fixture.debugElement.query(By.directive(ManualContactDialog)).componentInstance as ManualContactDialog;
    expect(dialog.item()?.id).toBe('pause-order');
    expect(dialog.message()).toContain('Можемо розпочати ремонт');
    expect(dialog.message()).toContain('1 січня 2027');
    http.expectNone('/api/auth/antiforgery');
    const recorded = vi.fn(); fixture.componentInstance.contactRecorded.subscribe(recorded);
    dialog.confirm(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/appointments/pause-order/manual-contact').flush(null);
    expect(recorded).toHaveBeenCalledOnce();
  });
  it('does not show dates for an early offer that became unavailable', () => {
    const fixture = create(); fixture.componentInstance.call(order);
    http.expectOne('/api/admin/repair-planning').flush(empty);
    http.expectOne('/api/appointments/early').flush({ ...order, status: 'Scheduled', manualContacts: [], history: [], repairPlan: null });
    const dialog = fixture.debugElement.query(By.directive(ManualContactDialog)).componentInstance as ManualContactDialog;
    expect(dialog.message()).toBe('');
    expect(dialog.error()).toBe('Пропозиція змінилася. Оновіть дані.');
    expect(dialog.canRecord()).toBe(false);
  });
  it('confirms the displayed pause snapshot and discards stale offers on conflict', () => {
    const fixture = create(); fixture.componentInstance.requestAccept(pausedCandidate, pause);
    (fixture.debugElement.query(By.directive(ConfirmDialog)).componentInstance as ConfirmDialog).confirm(); http.expectOne('/api/auth/antiforgery').flush(null);
    const post = http.expectOne('/api/admin/repair-planning/pause-order/accept-earlier');
    expect(post.request.body).toEqual({ version: 7, pauseId: 'pause-1', start: '2027-01-01', pauseBufferDays: 2, pauseReturn: '2027-01-11', customerAgreed: true });
    post.flush(null, { status: 409, statusText: 'Conflict' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Зайнятість або замовлення змінилися'); expect(fixture.nativeElement.querySelector('#early-title')).toBeNull();
    fixture.componentInstance.load(); http.expectOne('/api/admin/repair-planning').flush(empty); fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.attention')).toBeNull();
  });
  it('confirms an ordinary offer and reloads after successful saving', () => {
    const fixture = create(); fixture.componentInstance.requestAccept(order, null);
    (fixture.debugElement.query(By.directive(ConfirmDialog)).componentInstance as ConfirmDialog).confirm();
    http.expectOne('/api/auth/antiforgery').flush(null);
    const post = http.expectOne('/api/admin/repair-planning/early/accept-earlier');
    expect(post.request.body).toEqual({ version: 7, pauseId: null, start: '2027-01-01', pauseBufferDays: null, pauseReturn: null, customerAgreed: true });
    post.flush(null); http.expectOne('/api/admin/repair-planning').flush(empty); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Погоджену дату збережено');
    expect(fixture.nativeElement.querySelector('.attention')).toBeNull();
  });
  it('records a pause refusal and reloads the queue', () => {
    const fixture = create(); fixture.componentInstance.decline(pausedCandidate, pause); http.expectOne('/api/auth/antiforgery').flush(null);
    const post = http.expectOne('/api/admin/repair-planning/pause/pause-1/decline'); expect(post.request.body).toEqual({ candidateId: 'pause-order' }); post.flush(null);
    http.expectOne('/api/admin/repair-planning').flush(empty); fixture.detectChanges(); expect(fixture.nativeElement.textContent).toContain('Відмову зафіксовано');
  });
  it('shows independent pages of three early offers and retains the full list', () => {
    const offers = Array.from({ length: 5 }, (_, i) => ({ ...order, id: `early-${i}`, model: `Авто ${i}` }));
    const fixture = create({ ...overview, earlyOpportunities: offers });
    const section = () => fixture.nativeElement.querySelector('[aria-labelledby="early-title"]') as HTMLElement;
    expect(section().querySelectorAll('.offer')).toHaveLength(3);
    expect(section().textContent).toContain('Авто 0');
    const next = Array.from(section().querySelectorAll('button')).find(button => button.textContent?.includes('Наступні'))!;
    next.click(); fixture.detectChanges();
    expect(section().querySelectorAll('.offer')).toHaveLength(2);
    expect(section().textContent).toContain('Авто 4');
  });
});
