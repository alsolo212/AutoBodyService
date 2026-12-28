import { t } from '../../../core/i18n/locale';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, inject, output, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { ConfirmDialog } from '../../../shared/confirm-dialog/confirm-dialog';
import { calendarDate } from '../../../shared/time/kyiv-time';
import { ManualContactDialog } from '../manual-contact-dialog/manual-contact-dialog';
import { DashboardPager } from '../dashboard/dashboard-pager/dashboard-pager';
import { PauseOffer, PlanningOrder, PlanningOverview, RepairPlanningApi } from '../repair-planning-api';

interface Selection { candidate: PlanningOrder; pause: PauseOffer | null; }

@Component({ selector: 'app-repair-attention', imports: [RouterLink, ConfirmDialog, ManualContactDialog, DashboardPager],
  templateUrl: './repair-attention.html', styleUrl: './repair-attention.scss' })
export class RepairAttention {
  protected readonly t = t;
  private readonly api = inject(RepairPlanningApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly confirmation = viewChild.required(ConfirmDialog);
  private readonly contact = viewChild.required(ManualContactDialog);
  readonly contactRecorded = output<void>();
  private pending: Selection | null = null;
  readonly overdueOffset = signal(0);
  readonly earlyOffset = signal(0);
  readonly pauseOffset = signal(0);
  readonly overview = signal<PlanningOverview | null>(null);
  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly notice = signal('');
  readonly buffers = Array.from({ length: 15 }, (_, i) => i + 1);
  readonly date = calendarDate;
  readonly early = computed(() => this.overview()?.earlyOpportunities ?? (this.overview()?.earlyOpportunity ? [this.overview()!.earlyOpportunity!] : []));
  readonly pauses = computed(() => (this.overview()?.pauseOffers ?? []).filter(offer => !!offer.candidate));
  readonly overdue = computed(() => this.overview()?.overdue ?? []);
  readonly hasContent = computed(() => !!(this.early().length || this.pauses().length || this.overdue().length));
  page<T>(items: T[], offset: number) {
    const safe = Math.min(offset, Math.max(0, Math.ceil(items.length / 3) - 1) * 3);
    return { offset: safe, items: items.slice(safe, safe + 3), hasMore: safe + 3 < items.length };
  }

  constructor() { this.load(); }

  load() {
    if (this.loading() || this.saving()) return;
    this.loading.set(true); this.error.set('');
    this.api.overview().pipe(finalize(() => this.loading.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => this.overview.set({ ...result, overdue: result.overdue ?? [], pauseOffers: result.pauseOffers ?? [], pauseBufferDays: result.pauseBufferDays ?? 2 }),
      error: () => { this.overview.set(null); this.error.set(t('Не вдалося перевірити завантаження та пропозиції.')); },
    });
  }

  changeBuffer(event: Event) {
    const control = event.target as HTMLSelectElement;
    const current = this.overview();
    const days = Number(control.value);
    if (!current || this.loading() || this.saving() || !Number.isInteger(days) || days < 1 || days > 15) {
      if (current) control.value = String(current.pauseBufferDays);
      return;
    }
    if (days === current.pauseBufferDays) return;
    this.saving.set(true); this.error.set(''); this.notice.set('');
    this.api.setPauseBuffer(days).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => {
        this.saving.set(false); this.overview.set(null);
        this.notice.set(t('Запас збережено.')); this.load();
      },
      error: () => { control.value = String(current.pauseBufferDays); this.error.set(t('Не вдалося зберегти запас. Спробуйте ще раз.')); },
    });
  }

  call(candidate: PlanningOrder, pause: PauseOffer | null = null) {
    if (this.saving() || this.loading()) return;
    this.contact().open(candidate.id, 'Agreement', { expected: candidate, offer: { candidate, pauseId: pause?.pauseId ?? null } });
  }
  keep(candidate: PlanningOrder, pause: PauseOffer | null) {
    if (this.saving() || this.loading()) return;
    this.saving.set(true); this.error.set(''); this.notice.set('');
    this.api.dismiss(candidate, pause).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.saving.set(false); this.notice.set(t('Погоджений план залишено без змін.')); this.load(); },
      error: () => { this.error.set(t('Пропозиція змінилася або її не вдалося приховати. Оновіть дані.')); },
    });
  }
  decline(candidate: PlanningOrder, pause: PauseOffer) {
    if (this.saving() || this.loading()) return;
    this.saving.set(true); this.error.set(''); this.notice.set('');
    this.api.decline(pause.pauseId, candidate.id).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.saving.set(false); this.overview.set(null); this.notice.set(t('Відмову зафіксовано.')); this.load(); },
      error: () => { this.overview.set(null); this.error.set(t('Пропозиція змінилася або відмову не збережено. Оновіть дані.')); },
    });
  }
  requestAccept(candidate: PlanningOrder, pause: PauseOffer | null) {
    if (this.saving() || this.loading() || !candidate.alternativeStart || !candidate.alternativeFinish) return;
    this.pending = { candidate, pause }; this.confirmation().open();
  }
  accept() {
    const selected = this.pending; this.pending = null;
    if (!selected || this.saving() || this.loading()) return;
    this.saving.set(true); this.error.set(''); this.notice.set('');
    const { candidate, pause } = selected;
    this.api.accept(candidate, pause?.pauseId ?? null, pause?.bufferDays ?? null, pause?.expectedReturn ?? null)
      .pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
        next: () => { this.saving.set(false); this.overview.set(null); this.notice.set(t('Погоджену дату збережено.')); this.load(); },
        error: (error: unknown) => {
          this.overview.set(null);
          this.error.set(error instanceof HttpErrorResponse && error.status === 409
            ? t('Зайнятість або замовлення змінилися. Оновіть пропозиції та перевірте знову.')
            : t('Не вдалося зберегти дату. Оновіть пропозиції та спробуйте ще раз.'));
        },
      });
  }
}
