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
    expect(fixture.nativeElement.textContent).toContain('2026-11-01: 4 / 3');
    expect(fixture.nativeElement.textContent).toContain('Перевантаження');
    component.save(); http.expectOne('/api/auth/antiforgery').flush(null);
    const save = http.expectOne('/api/admin/repair-capacity'); expect(save.request.body).toEqual({ workplaces: 4 }); save.flush(null);
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 4, inProgress: 2, days: [] }); fixture.detectChanges();
    expect(component.hasUnsavedChanges()).toBe(false); expect(fixture.nativeElement.textContent).toContain('Кількість робочих місць збережено');
  });
  it('reports failure and retains the workplace draft through retry', () => {
    const fixture = TestBed.createComponent(WorkplaceSettings); fixture.detectChanges();
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 1, days: [] });
    const component = fixture.componentInstance;
    component.capacityForm.controls.workplaces.setValue(5); component.capacityForm.markAsDirty();
    component.load(); http.expectOne(r => r.url === '/api/admin/repair-capacity').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Не вдалося завантажити');
    component.load(); http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 1, days: [] });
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
    http.expectOne(r => r.url === '/api/admin/repair-capacity').flush({ workplaces: 3, inProgress: 1, days: [] });
    const component = fixture.componentInstance;
    component.capacityForm.controls.workplaces.setValue(5); component.capacityForm.markAsDirty();
    component.save(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/admin/repair-capacity').flush(null, { status: 500, statusText: 'Error' }); fixture.detectChanges();
    expect(component.capacityForm.controls.workplaces.value).toBe(5);
    expect(component.hasUnsavedChanges()).toBe(true);
    expect(fixture.nativeElement.querySelector('[role="alert"]').textContent).toContain('Не вдалося зберегти');
  });
});
