import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { WorkplaceSettings } from './workplace-settings';

describe('WorkplaceSettings', () => {
  let http: HttpTestingController;
  beforeEach(() => { TestBed.configureTestingModule({ imports: [WorkplaceSettings], providers: [provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => http.verify());
  it('preserves an edited capacity while switching the planned month and saves it', () => {
    const fixture = TestBed.createComponent(WorkplaceSettings); fixture.detectChanges();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 2, days: [] }); fixture.detectChanges();
    const component = fixture.componentInstance;
    component.capacityForm.controls.workplaces.setValue(4); component.capacityForm.markAsDirty();
    component.monthForm.controls.month.setValue('2026-11'); component.load();
    const month = http.expectOne(r => r.url === '/api/admin/repair-capacity');
    expect(month.request.params.get('date')).toBe('2026-11-01');
    month.flush({ workplaces: 3, inProgress: 2, days: [{ date: '2026-11-01', reserved: 4 }] }); fixture.detectChanges();
    expect(component.capacityForm.controls.workplaces.value).toBe(4);
    const day = fixture.nativeElement.querySelector('.calendar-day') as HTMLElement;
    expect(day.textContent).toContain('4/3');
    expect(day.getAttribute('aria-label')).toContain('01.11.2026: заплановано 4 із 3 місць, перевантаження');
    expect(day.classList.contains('calendar-day--overloaded')).toBe(true);
    expect(fixture.nativeElement.querySelectorAll('.calendar-blank')).toHaveLength(6);
    component.save(); http.expectOne('/api/auth/antiforgery').flush(null);
    const save = http.expectOne('/api/admin/repair-capacity'); expect(save.request.body).toEqual({ workplaces: 4, additionalOrders: 3 }); save.flush(null);
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 4, inProgress: 2, days: [] }); fixture.detectChanges();
    expect(component.hasUnsavedChanges()).toBe(false); expect(fixture.nativeElement.textContent).toContain('Налаштування робочих місць збережено');
  });
  it('shows actual load and editable capacity before the collapsed calendar with all returned days', () => {
    const fixture = TestBed.createComponent(WorkplaceSettings); fixture.detectChanges();
    const days = Array.from({ length: 29 }, (_, i) => ({ date: `2028-02-${String(i + 1).padStart(2, '0')}`, reserved: i === 28 ? 4 : 2 }));
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 4, days }); fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.actual-capacity')?.textContent).toContain('Зайнято 4 із 3');
    expect(root.querySelector('.actual-capacity [role="alert"]')?.textContent).toContain('перевищує');
    expect(root.querySelector('.capacity-form')!.compareDocumentPosition(root.querySelector('.planned-capacity')!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect((root.querySelector('details') as HTMLDetailsElement).open).toBe(false);
    expect(root.querySelectorAll('.calendar-day')).toHaveLength(29);
    expect(root.querySelectorAll('.calendar-blank')).toHaveLength(1);
    expect(root.querySelector('.calendar-day:last-child')?.getAttribute('aria-label')).toContain('29.02.2028: заплановано 4 із 3 місць, перевантаження');
    expect(root.querySelectorAll('.calendar-day--overloaded')).toHaveLength(1);
  });
  it('shows unconfigured capacity without falsely marking planned days as overloaded', () => {
    const fixture = TestBed.createComponent(WorkplaceSettings); fixture.detectChanges();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: null, inProgress: 1, days: [{ date: '0002-01-01', reserved: 8 }] }); fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.actual-capacity')?.textContent).toContain('Кількість місць не налаштовано');
    expect(root.querySelector('.calendar-day')?.textContent).toContain('8/—');
    expect(root.querySelector('.calendar-day')?.getAttribute('aria-label')).toContain('кількість місць не налаштовано');
    expect(root.querySelector('.calendar-day--overloaded')).toBeNull();
    expect(root.querySelectorAll('.calendar-blank')).toHaveLength(1);
  });
  it('reports failure and retains the workplace draft through retry', () => {
    const fixture = TestBed.createComponent(WorkplaceSettings); fixture.detectChanges();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 1, days: [] });
    const component = fixture.componentInstance;
    component.capacityForm.controls.workplaces.setValue(5); component.capacityForm.markAsDirty();
    component.load(); http.expectOne(r => r.url === '/api/admin/repair-capacity').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити');
    (fixture.nativeElement.querySelector('[role="alert"] button') as HTMLButtonElement).click();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 1, days: [] });
    expect(component.capacityForm.controls.workplaces.value).toBe(5); expect(component.hasUnsavedChanges()).toBe(true);
  });
  it('rejects zero and fractional workplaces without issuing a save', () => {
    const fixture = TestBed.createComponent(WorkplaceSettings); fixture.detectChanges();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: null, inProgress: 0, days: [] });
    const component = fixture.componentInstance;
    component.capacityForm.controls.workplaces.setValue(0); component.save();
    component.capacityForm.controls.workplaces.setValue(1.5); component.save();
    http.expectNone('/api/auth/antiforgery');
  });
  it('retains the edited workplace count after a rejected save', () => {
    const fixture = TestBed.createComponent(WorkplaceSettings); fixture.detectChanges();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 1, days: [{ date: '2026-12-01', reserved: 2 }] });
    const component = fixture.componentInstance;
    component.capacityForm.controls.workplaces.setValue(5); component.capacityForm.markAsDirty();
    component.save(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/repair-capacity').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(component.capacityForm.controls.workplaces.value).toBe(5);
    expect(component.hasUnsavedChanges()).toBe(true);
    expect(fixture.nativeElement.querySelector('[role="alert"]').textContent).toContain('Не вдалося зберегти');
    expect(fixture.nativeElement.querySelector('.calendar-day').textContent).toContain('2/3');
  });
});
