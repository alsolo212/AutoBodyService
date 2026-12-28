import { t } from '../../../core/i18n/locale';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, Input, OnChanges, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Observable, finalize } from 'rxjs';
import { ConfirmDialog } from '../../../shared/confirm-dialog/confirm-dialog';
import { ManualContactDialog } from '../manual-contact-dialog/manual-contact-dialog';
import { PauseOffer, PlanningOrder, PlanningOverview, RepairPlanningApi } from '../repair-planning-api';
import { calendarDate } from '../../../shared/time/kyiv-time';

@Component({ selector: 'app-repair-offer', imports: [RouterLink, ConfirmDialog, ManualContactDialog], templateUrl: './repair-offer.html', styleUrl: './repair-offer.scss' })
export class RepairOffer implements OnChanges {
  protected readonly t = t;
  @Input() pauseId: string | null = null;
  private readonly api = inject(RepairPlanningApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly confirmation = viewChild.required(ConfirmDialog);
  private readonly contact = viewChild.required(ManualContactDialog);
  readonly calendarDate = calendarDate;
  readonly candidate = signal<PlanningOrder | null>(null);
  readonly loading = signal(false); readonly saving = signal(false); readonly error = signal(''); readonly notice = signal('');
  readonly expectedReturn = signal<string | null>(null);
  readonly bufferDays = signal<number | null>(null);
  private pending: PlanningOrder | null = null;
  ngOnChanges() { this.load(); }
  load() {
    this.loading.set(true); this.error.set('');
    const request: Observable<PauseOffer | PlanningOverview> = this.pauseId ? this.api.pauseOffer(this.pauseId) : this.api.overview();
    request.pipe(finalize(() => this.loading.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => { if ('candidate' in result) { this.candidate.set(result.candidate); this.expectedReturn.set(result.expectedReturn); this.bufferDays.set(result.bufferDays); } else this.candidate.set(result.earlyOpportunity); },
      error: () => { this.candidate.set(null); this.error.set(t('Не вдалося перевірити пропозиції.')); },
    });
  }
  call() {
    const candidate = this.candidate();
    if (candidate) this.contact().open(candidate.id, 'Agreement', { expected: candidate, offer: { candidate, pauseId: this.pauseId } });
  }
  decline() {
    const item = this.candidate(); if (!item || this.saving()) return;
    if (!this.pauseId) {
      this.saving.set(true);
      this.api.dismiss(item, null).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
        next: () => { this.notice.set(t('План залишено без змін.')); this.load(); },
        error: () => { this.candidate.set(null); this.error.set(t('Пропозиція змінилася. Оновіть дані.')); },
      });
      return;
    }
    this.saving.set(true); this.api.decline(this.pauseId, item.id).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.notice.set(t('Відмову зафіксовано. Шукаємо наступний ремонт.')); this.load(); },
      error: () => { this.candidate.set(null); this.error.set(t('Пропозиція змінилася. Оновіть дані.')); },
    });
  }
  requestAccept() { const item = this.candidate(); if (item && !this.saving()) { this.pending = item; this.confirmation().open(); } }
  accept() {
    const item = this.pending; this.pending = null; if (!item || this.saving()) return;
    this.saving.set(true); this.api.accept(item, this.pauseId, this.pauseId ? this.bufferDays() : null, this.pauseId ? this.expectedReturn() : null).pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.notice.set(t('Погоджену дату збережено.')); this.load(); },
      error: (error: unknown) => { this.error.set(error instanceof HttpErrorResponse && error.status === 409 ? t('Зайнятість або замовлення змінилися. Перевірте нову пропозицію.') : t('Не вдалося зберегти дату.')); this.candidate.set(null); },
    });
  }
}
