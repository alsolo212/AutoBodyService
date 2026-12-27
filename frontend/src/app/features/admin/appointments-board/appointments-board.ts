import { t } from '../../../core/i18n/locale';
import { AdminShell } from '../../../layout/admin-shell/admin-shell';
import { CdkDrag, CdkDragDrop, CdkDragHandle, CdkDropList, CdkDropListGroup } from '@angular/cdk/drag-drop';
import { HttpErrorResponse } from '@angular/common/http';
import { DOCUMENT } from '@angular/common';
import { Component, DestroyRef, ElementRef, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, NavigationStart, Router, RouterLink } from '@angular/router';
import { Subject, catchError, filter, finalize, forkJoin, map, of, switchMap } from 'rxjs';
import { AppointmentStatus, price, repairPeriod, statusLabel } from '../../appointments/appointments-api';
import { AdminAppointmentApi, AdminBoardCard, AdminBoardFilter, AdminBoardPage } from '../appointment-details/admin-appointment-api';
import { ConfirmDialog } from '../../../shared/confirm-dialog/confirm-dialog';
import { calendarDate, kyivNumeric } from '../../../shared/time/kyiv-time';
import { BoardSnapshot, BoardState, StatusFilter } from './board-state';
import { RepairCapacityApi } from '../repair-capacity-api';

interface Column { status: AppointmentStatus; page: number; total: number; items: AdminBoardCard[]; filtered: boolean; }
const statuses: AppointmentStatus[] = ['AwaitingInspection', 'Scheduled', 'InProgress', 'AwaitingPayment', 'Completed', 'Cancelled'];
const filterStatuses: AppointmentStatus[] = ['AwaitingInspection', 'Scheduled', 'InProgress', 'Paused', 'AwaitingPayment', 'Completed', 'Cancelled'];
const successor: Partial<Record<AppointmentStatus, AppointmentStatus>> = {
  AwaitingInspection: 'Scheduled', Scheduled: 'InProgress', InProgress: 'AwaitingPayment', Paused: 'InProgress', AwaitingPayment: 'Completed',
};
const predecessor: Partial<Record<AppointmentStatus, AppointmentStatus>> = {
  Scheduled: 'AwaitingInspection', InProgress: 'Scheduled', Paused: 'Scheduled', AwaitingPayment: 'InProgress', Completed: 'AwaitingPayment',
};
const emptyColumns = (): Column[] => statuses.map(status => ({ status, page: 1, total: 0, items: [], filtered: false }));

@Component({ selector: 'app-appointments-board', imports: [AdminShell, RouterLink, ReactiveFormsModule, CdkDropListGroup, CdkDropList, CdkDrag, CdkDragHandle, ConfirmDialog],
  host: { '(document:pointerdown)': 'closeMenusOutside($event)', '(document:keydown.escape)': 'closeMenusOnEscape()' },
  templateUrl: './appointments-board.html', styleUrl: './appointments-board.scss' })
export class AppointmentsBoard {
  protected readonly t = t;
  private readonly api = inject(AdminAppointmentApi);
  private readonly capacityApi = inject(RepairCapacityApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly boardState = inject(BoardState);
  private readonly destroyRef = inject(DestroyRef);
  private readonly document = inject(DOCUMENT);
  private readonly host: ElementRef<HTMLElement> = inject(ElementRef);
  private readonly transitionDialog = viewChild<ConfirmDialog>('transitionDialog');
  private readonly rollbackDialog = viewChild.required<ElementRef<HTMLDialogElement>>('rollbackDialog');
  private readonly inspectionDialog = viewChild.required<ElementRef<HTMLDialogElement>>('inspectionDialog');
  private readonly fb = inject(NonNullableFormBuilder);
  private readonly reloads = new Subject<void>();
  private capacityRequest = 0;
  private filter: AdminBoardFilter = { search: '', from: '', to: '', sort: 'inspection', direction: 'asc', pageSize: 10 };
  private selectedStatus: StatusFilter = '';
  private pendingScroll: Pick<BoardSnapshot, 'scrollY' | 'scrollLeft'> | null = null;
  private pendingStatus: AppointmentStatus | null = null;
  readonly columns = signal<Column[]>(emptyColumns());
  readonly loading = signal(true);
  readonly hasLoaded = signal(false);
  readonly workplaces = signal<number | null>(null);
  readonly capacityState = signal<'loading' | 'ready' | 'error'>('loading');
  readonly saving = signal(false);
  readonly filtersExpanded = signal(false);
  readonly error = signal('');
  readonly actionMessage = signal('');
  readonly success = signal('');
  readonly pendingTransition = signal<{ card: AdminBoardCard; target: AppointmentStatus } | null>(null);
  readonly pendingRollback = signal<{ card: AdminBoardCard; target: AppointmentStatus } | null>(null);
  readonly pendingInspection = signal<AdminBoardCard | null>(null);
  readonly rollbackError = signal('');
  readonly rollbackReason = this.fb.control('', [Validators.required, Validators.maxLength(500)]);
  readonly statusLabel = statusLabel;
  readonly price = price;
  readonly repairPeriod = repairPeriod;
  readonly calendarDate = calendarDate;
  readonly format = (value: string) => kyivNumeric(value, true);
  readonly statuses = statuses;
  readonly filterStatuses = filterStatuses;
  readonly filterForm = this.fb.group({ search: ['', Validators.maxLength(100)], status: this.fb.control<StatusFilter>(''),
    from: [''], to: [''], sort: ['inspection'], direction: ['asc'], pageSize: [10] });

  constructor() {
    const previous = this.router.lastSuccessfulNavigation()?.finalUrl?.toString().split('?')[0].split('#')[0] ?? '';
    const restored = this.boardState.take(previous);
    if (restored) {
      this.filter = restored.filter; this.selectedStatus = restored.status;
      this.filterForm.setValue(restored.draft);
      this.columns.update(columns => columns.map(column => ({ ...column, page: restored.pages[column.status] ?? 1 })));
      this.filtersExpanded.set(restored.filtersExpanded);
      this.pendingScroll = { scrollY: restored.scrollY, scrollLeft: restored.scrollLeft };
    } else {
      const requestedStatus = this.route.snapshot.queryParamMap.get('status');
      if (requestedStatus && filterStatuses.includes(requestedStatus as AppointmentStatus)) {
        this.selectedStatus = requestedStatus as AppointmentStatus;
        this.filterForm.controls.status.setValue(this.selectedStatus);
        this.pendingStatus = this.selectedStatus;
        if (requestedStatus === 'AwaitingInspection' && this.route.snapshot.queryParamMap.get('onlyUninspected') === 'true') this.filter.onlyUninspected = true;
      }
    }
    this.router.events.pipe(filter((event): event is NavigationStart => event instanceof NavigationStart), takeUntilDestroyed(this.destroyRef)).subscribe(event => {
      const path = event.url.split('?')[0].split('#')[0];
      if (/^\/admin\/appointments\/(?!new$)[^/]+$/.test(path)) this.rememberBoard(path);
    });
    this.reloads.pipe(switchMap(() => {
      this.loading.set(true); this.error.set('');
      const columns = this.columns();
      return forkJoin(columns.map(column => this.selectedStatus && column.status !== this.selectedStatus && !(column.status === 'InProgress' && this.selectedStatus === 'Paused')
        ? of({ status: column.status, page: null })
        : this.api.list(column.status === 'InProgress' && this.selectedStatus === 'Paused' ? 'Paused' : column.status, column.page,
          column.status === 'Completed' || column.status === 'Cancelled' ? { ...this.filter, sort: 'lateststatus', direction: 'desc' } : this.filter,
          column.status === 'InProgress' && this.selectedStatus === '').pipe(map(page => ({ status: column.status, page }))))).pipe(
        catchError((error: unknown) => {
          this.error.set(error instanceof HttpErrorResponse && error.status === 403 ? t('Доступ до замовлень заборонено.') :
            error instanceof HttpErrorResponse && error.status === 401 ? t('Сесію завершено. Увійдіть знову.') : t('Не вдалося завантажити замовлення. Спробуйте ще раз.'));
          return of(null);
        }), finalize(() => this.loading.set(false)),
      );
    }), takeUntilDestroyed(this.destroyRef)).subscribe(result => {
      if (!result) return;
      const outOfRange = result.some(({ page }) => page && page.page > Math.max(1, Math.ceil(page.total / this.filter.pageSize)));
      if (outOfRange) {
        this.columns.update(columns => columns.map(column => {
          const page = result.find(x => x.status === column.status)!.page;
          return page ? { ...column, page: Math.min(page.page, Math.max(1, Math.ceil(page.total / this.filter.pageSize))) } : column;
        }));
        this.reload(); return;
      }
      this.columns.update(columns => columns.map(column => {
        const page = result.find(x => x.status === column.status)!.page;
        return page ? { ...column, page: page.page, total: page.total, items: page.items, filtered: false }
          : { ...column, page: 1, total: 0, items: [], filtered: true };
      }));
      this.hasLoaded.set(true);
      this.restoreScroll();
      this.showRequestedStatus();
    });
    this.reload();
  }
  next(status: AppointmentStatus): AppointmentStatus | null { return successor[status] ?? null; }
  openInspection(card: AdminBoardCard) {
    if (this.saving() || this.loading()) return;
    this.actionMessage.set(''); this.pendingInspection.set(card);
    this.inspectionDialog().nativeElement.showModal();
  }
  confirmInspection() {
    const card = this.pendingInspection();
    if (!card || this.saving()) return;
    this.saving.set(true);
    const request = card.inspectionPerformed ? this.api.clearInspection(card.id, card.version) : this.api.recordInspection(card.id, card.version);
    request.pipe(finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: () => { this.inspectionDialog().nativeElement.close(); this.success.set(card.inspectionPerformed ? t('Позначку скасовано.') : t('Огляд проведено. Очікує погодження.')); this.reload(); },
      error: () => { this.inspectionDialog().nativeElement.close(); this.actionMessage.set(t('Не вдалося зберегти огляд. Оновіть дошку та перевірте стан замовлення.')); this.reload(); },
    });
  }
  closeMenusOutside(event: Event) {
    for (const menu of this.host.nativeElement.querySelectorAll<HTMLDetailsElement>('.card-menu[open]'))
      if (!event.composedPath().includes(menu)) menu.open = false;
  }
  closeMenusOnEscape() {
    for (const menu of this.host.nativeElement.querySelectorAll<HTMLDetailsElement>('.card-menu[open]')) {
      const restoreFocus = menu.contains(this.document.activeElement);
      menu.open = false;
      if (restoreFocus) menu.querySelector<HTMLElement>('summary')?.focus();
    }
  }
  previous(status: AppointmentStatus): AppointmentStatus | null { return predecessor[status] ?? null; }
  canCancel(status: AppointmentStatus) { return status === 'AwaitingInspection' || status === 'Scheduled' || status === 'InProgress' || status === 'Paused'; }
  readonly canEnter = (drag: CdkDrag<AdminBoardCard>, drop: CdkDropList<Column>) =>
    !this.loading() && !this.saving() && !this.error() && (this.next(drag.data.status) === drop.data.status || this.previous(drag.data.status) === drop.data.status);
  dropped(event: CdkDragDrop<Column, Column, AdminBoardCard>) {
    if (!event.isPointerOverContainer || !this.canEnter(event.item, event.container)) return;
    if (event.previousContainer === event.container && event.item.data.status !== 'Paused') return;
    const card = event.item.data, target = event.container.data.status;
    if (this.previous(card.status) === target) this.openRollback(card, target);
    else this.advance(card, target);
  }
  openRollback(card: AdminBoardCard, target: AppointmentStatus) {
    if (this.loading() || this.saving() || this.previous(card.status) !== target) return;
    this.actionMessage.set(''); this.success.set(''); this.rollbackError.set(''); this.rollbackReason.reset('');
    this.pendingRollback.set({ card, target }); this.rollbackDialog().nativeElement.showModal();
  }
  closeRollback() { if (!this.saving()) this.rollbackDialog().nativeElement.close(); }
  rollbackClosed() { this.pendingRollback.set(null); this.rollbackError.set(''); }
  cancelRollback(event: Event) { if (this.saving()) event.preventDefault(); }
  confirmRollback() {
    const pending = this.pendingRollback();
    if (!pending || this.loading() || this.saving()) return;
    this.rollbackReason.markAsTouched();
    const reason = this.rollbackReason.value.trim();
    if (!reason || this.rollbackReason.invalid) { this.rollbackError.set(t('Вкажіть причину повернення (до 500 символів).')); return; }
    const { card, target } = pending;
    const columnStatus = card.status === 'Paused' ? 'InProgress' : card.status;
    const current = this.columns().find(column => column.status === columnStatus)?.items.find(item => item.id === card.id);
    if (!current || current.version !== card.version || current.status !== card.status || this.previous(current.status) !== target) {
      this.rollbackError.set(t('Замовлення змінилося. Закрийте вікно та перевірте актуальний стан на дошці.'));
      this.reload(); return;
    }
    this.rollbackError.set(''); this.saving.set(true);
    this.api.correctStatus(card.id, { version: card.version, target, reason, confirmed: true }).pipe(
      finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: () => {
        this.saving.set(false); this.rollbackDialog().nativeElement.close(); this.pendingRollback.set(null);
        this.success.set(t('Етап замовлення повернуто.')); this.reload();
      },
      error: (error: unknown) => {
        this.rollbackError.set(error instanceof HttpErrorResponse && error.status === 409
          ? t('Замовлення змінилося, цей етап недоступний або бракує місць. Перевірте актуальний стан і спробуйте ще раз.')
          : error instanceof HttpErrorResponse && error.status === 403 ? t('Доступ до дії заборонено.')
          : error instanceof HttpErrorResponse && error.status === 401 ? t('Сесію завершено. Увійдіть знову.')
          : error instanceof HttpErrorResponse && error.status === 404 ? t('Замовлення не знайдено. Перевірте актуальний стан.')
          : t('Не вдалося повернути етап. Перевірте дані та спробуйте ще раз.'));
        if (error instanceof HttpErrorResponse && (error.status === 409 || error.status === 404)) this.reload();
      },
    });
  }
  applyFilters() {
    this.filterForm.markAllAsTouched();
    const value = this.filterForm.getRawValue();
    if (this.filterForm.invalid || (value.from && value.to && value.from > value.to)) {
      this.filtersExpanded.set(true); this.error.set(t('Перевірте пошук і діапазон дат.')); return;
    }
    this.filter = { search: value.search, from: value.from, to: value.to, sort: value.sort, direction: value.direction, pageSize: Number(value.pageSize) };
    this.selectedStatus = value.status; this.actionMessage.set(''); this.success.set(''); this.resetPages(); this.reload();
  }
  changePage(status: AppointmentStatus, delta: number) {
    if (this.loading() || this.saving()) return;
    const col = this.columns().find(c => c.status === status); if (!col || col.filtered) return;
    const page = col.page + delta, max = Math.max(1, Math.ceil(col.total / this.filter.pageSize));
    if (page < 1 || page > max) return;
    this.columns.update(columns => columns.map(c => c.status === status ? { ...c, page } : c));
    this.reload();
  }
  maxPage(column: Column) { return Math.max(1, Math.ceil(column.total / this.filter.pageSize)); }
  onlyUninspected(): boolean { return !!this.filter.onlyUninspected; }
  hasAdvancedFilters(): boolean { return !!this.filter.onlyUninspected || !!this.selectedStatus || !!this.filter.from || !!this.filter.to || this.filter.sort !== 'inspection' || this.filter.direction !== 'asc' || this.filter.pageSize !== 10; }
  scrollToStatus(status: AppointmentStatus) {
    const heading = this.document.getElementById(`column-${status === 'Paused' ? 'InProgress' : status}`);
    heading?.focus({ preventScroll: true });
    heading?.scrollIntoView?.({ block: 'start', inline: 'nearest' });
  }
  advance(card: AdminBoardCard, target = this.next(card.status)) {
    if (!target || target !== this.next(card.status) || this.loading() || this.saving()) return;
    this.actionMessage.set(''); this.success.set('');
    if (card.status === 'Scheduled' && target === 'InProgress' && !card.registrationNumber) {
      void this.router.navigate(['/admin/appointments', card.id], { queryParams: { action: 'start', version: card.version } }); return;
    }
    if (target === 'Scheduled' || target === 'Completed' || card.status === 'Paused') {
      const action = card.status === 'Paused' ? 'resume' : target === 'Completed' ? 'complete' : card.repairPlan ? 'schedule' : 'plan';
      void this.router.navigate(['/admin/appointments', card.id], { queryParams: { action, version: card.version } }); return;
    }
    this.pendingTransition.set({ card, target });
    this.transitionDialog()?.open();
  }
  confirmAdvance() {
    const pending = this.pendingTransition(); this.pendingTransition.set(null);
    if (!pending || this.loading() || this.saving()) return;
    const { card, target } = pending;
    const current = this.columns().find(column => column.status === card.status)?.items.find(item => item.id === card.id);
    if (!current || current.version !== card.version || this.next(current.status) !== target) {
      this.actionMessage.set(t('Замовлення змінилося. Оновіть дошку та перевірте стан.')); this.reload(); return;
    }
    this.saving.set(true);
    this.api.transition(card.id, { version: card.version, target }).pipe(
      finalize(() => this.saving.set(false)), takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: () => { this.success.set(t('Статус оновлено.')); this.reload(); },
      error: (error: unknown) => {
        this.actionMessage.set(error instanceof HttpErrorResponse && error.status === 409
          ? t('Замовлення або зайнятість місць змінилися, або досягнуто дозволеного ліміту. Дошку оновлено; перевірте стан перед наступною дією.')
          : error instanceof HttpErrorResponse && error.status === 403 ? t('Доступ до дії заборонено.')
          : error instanceof HttpErrorResponse && error.status === 401 ? t('Сесію завершено. Увійдіть знову.')
          : error instanceof HttpErrorResponse && error.status === 404 ? t('Замовлення не знайдено. Дошку оновлено.')
          : t('Не вдалося змінити статус. Перевірте стан замовлення та спробуйте ще раз.'));
        this.reload();
      },
    });
  }
  cancel(card: AdminBoardCard) {
    if (!this.canCancel(card.status) || this.loading() || this.saving()) return;
    void this.router.navigate(['/admin/appointments', card.id], { queryParams: { action: 'cancel', version: card.version } });
  }
  reschedule(card: AdminBoardCard) {
    if (card.status !== 'AwaitingInspection' || card.inspectionPerformed || this.loading() || this.saving()) return;
    void this.router.navigate(['/admin/appointments', card.id], { queryParams: { action: 'reschedule', version: card.version } });
  }
  reload() {
    const request = ++this.capacityRequest;
    this.capacityState.set('loading');
    const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
    this.capacityApi.overview(today).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => { if (request === this.capacityRequest) { this.workplaces.set(result.workplaces); this.capacityState.set('ready'); } },
      error: () => { if (request === this.capacityRequest) { this.workplaces.set(null); this.capacityState.set('error'); } },
    });
    this.reloads.next();
  }
  capacityLabel(total: number): string {
    const count = t('Замовлень у колонці: {0}. ', total);
    if (this.capacityState() === 'loading') return count + t('Кількість робочих місць завантажується.');
    if (this.capacityState() === 'error') return count + t('Не вдалося завантажити кількість робочих місць.');
    return count + (this.workplaces() === null ? t('Кількість робочих місць не налаштовано.') : t('Робочих місць: {0}.', this.workplaces()));
  }
  private rememberBoard(detailsPath: string): void {
    const viewport = this.document.defaultView;
    this.boardState.save({ filter: { ...this.filter }, status: this.selectedStatus, draft: this.filterForm.getRawValue(),
      pages: Object.fromEntries(this.columns().map(column => [column.status, column.page])),
      scrollY: viewport?.scrollY ?? 0, scrollLeft: this.document.querySelector<HTMLElement>('.board-scroll')?.scrollLeft ?? 0,
      filtersExpanded: this.filtersExpanded() }, detailsPath);
  }
  private restoreScroll(): void {
    const position = this.pendingScroll;
    const viewport = this.document.defaultView;
    if (!position || !viewport) return;
    this.pendingScroll = null;
    viewport.requestAnimationFrame(() => viewport.requestAnimationFrame(() => {
      if (this.destroyRef.destroyed) return;
      const board = this.document.querySelector<HTMLElement>('.board-scroll');
      if (board) board.scrollLeft = position.scrollLeft;
      viewport.scrollTo({ top: position.scrollY, behavior: 'instant' });
    }));
  }
  private showRequestedStatus(): void {
    const status = this.pendingStatus; const viewport = this.document.defaultView;
    if (!status || !viewport) return;
    this.pendingStatus = null;
    viewport.requestAnimationFrame(() => viewport.requestAnimationFrame(() => {
      if (!this.destroyRef.destroyed) this.scrollToStatus(status);
    }));
  }
  private resetPages() { this.columns.update(columns => columns.map(column => ({ ...column, page: 1 }))); }
}
