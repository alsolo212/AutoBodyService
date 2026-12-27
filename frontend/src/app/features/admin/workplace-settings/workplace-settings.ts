import { t } from '../../../core/i18n/locale';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { finalize } from 'rxjs';
import { RepairCapacityApi, RepairCapacityOverview } from '../repair-capacity-api';

const currentMonth = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit' }).format(new Date());

@Component({ selector: 'app-workplace-settings', imports: [ReactiveFormsModule], templateUrl: './workplace-settings.html', styleUrl: './workplace-settings.scss' })
export class WorkplaceSettings {
  protected readonly t = t;
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly api = inject(RepairCapacityApi);
  private readonly destroyRef = inject(DestroyRef);
  readonly monthForm = this.fb.group({ month: [currentMonth(), [Validators.required, Validators.pattern(/^\d{4}-(0[1-9]|1[0-2])$/), control => control.value >= '0002-01' && control.value <= '9998-12' ? null : { monthRange: true }]] });
  readonly capacityForm = this.fb.group({ workplaces: [1, [Validators.required, Validators.min(1)]], additionalOrders: [3, [Validators.required, Validators.min(0), Validators.max(10)]] });
  readonly capacity = signal<RepairCapacityOverview | null>(null);
  readonly displayedMonth = signal('');
  readonly loading = signal(false); readonly saving = signal(false);
  readonly error = signal(''); readonly message = signal('');
  readonly weekdays = [t('Пн'), t('Вт'), t('Ср'), t('Чт'), t('Пт'), t('Сб'), t('Нд')];
  private serial = 0;
  constructor() { this.load(); }
  leadingDays(days: RepairCapacityOverview['days']): number[] {
    if (!days.length) return [];
    const weekday = new Date(`${days[0].date}T00:00:00Z`).getUTCDay();
    return Array.from({ length: (weekday + 6) % 7 }, (_, index) => index);
  }
  dayLabel(day: RepairCapacityOverview['days'][number], workplaces: number | null): string {
    const [year, month, date] = day.date.split('-');
    const count = workplaces === null ? t('кількість місць не налаштовано') : t('із {0} місць', workplaces);
    return t('{0}.{1}.{2}: заплановано {3} {4}{5}', date, month, year, day.reserved, count, workplaces !== null && day.reserved > workplaces ? ', перевантаження' : '');
  }
  hasUnsavedChanges() { return this.capacityForm.dirty; }
  load() {
    if (this.monthForm.invalid || this.saving()) return;
    const month = this.monthForm.controls.month.value;
    const serial = ++this.serial;
    this.loading.set(true); this.error.set('');
    this.api.overview(`${month}-01`).pipe(finalize(() => { if (serial === this.serial) this.loading.set(false); }), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => {
        if (serial !== this.serial || this.monthForm.controls.month.value !== month) return;
        this.capacity.set(result); this.displayedMonth.set(month);
        if (!this.capacityForm.dirty) this.capacityForm.setValue({ workplaces: result.workplaces ?? 1, additionalOrders: result.additionalOrders ?? 3 });
      },
      error: () => { if (serial === this.serial) { this.capacity.set(null); this.error.set(t('Не вдалося завантажити зайнятість робочих місць.')); } },
    });
  }
  save() {
    const workplaces = this.capacityForm.controls.workplaces.value;
    const additionalOrders = this.capacityForm.controls.additionalOrders.value;
    if (this.saving() || this.loading() || this.capacityForm.invalid || !Number.isSafeInteger(workplaces) || !Number.isSafeInteger(additionalOrders)) return;
    this.saving.set(true); this.error.set(''); this.message.set('');
    this.api.save(workplaces, additionalOrders).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.capacityForm.markAsPristine(); this.message.set(t('Налаштування робочих місць збережено.')); this.saving.set(false); this.load(); },
      error: () => this.error.set(t('Не вдалося зберегти налаштування місць.')),
    });
  }
}
