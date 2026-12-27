import { t } from '../../../core/i18n/locale';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { NotificationItem, NotificationRealtime } from '../../../core/notification-realtime';
import { AuthService } from '../../../core/auth';
import { notificationLink } from '../../../shared/notification-bell/notification-bell';
import { kyivTime } from '../../../shared/time/kyiv-time';

@Component({ selector: 'app-notification-inbox', imports: [RouterLink], templateUrl: './notification-inbox.html', styleUrl: './notification-inbox.scss' })
export class NotificationInbox {
  protected readonly t = t;
  readonly showEyebrow = input(true);
  readonly notifications = inject(NotificationRealtime);
  readonly auth = inject(AuthService);
  readonly filter = signal<'all' | 'unread'>('all');
  private readonly openIds = signal<Set<string>>(new Set());
  private readonly keepOpen = signal<Set<string>>(new Set());
  private readonly held = signal<Map<string, NotificationItem>>(new Map());
  private readonly sessionIdentity = computed(() => {
    const session = this.auth.session();
    return session ? `${this.auth.sessionVersion()}|${session.phone}|${[...session.roles].sort().join(',')}|${session.mustChangePassword}` : null;
  });
  readonly visible = computed(() => {
    const items = this.notifications.inboxItems();
    if (this.filter() !== 'unread') return items;
    const combined = new Map(items.filter(item => !item.readAtUtc || this.keepOpen().has(item.id)).map(item => [item.id, item]));
    for (const [id, item] of this.held()) if (this.keepOpen().has(id) && !combined.has(id)) combined.set(id, item);
    return [...combined.values()].sort((a, b) => Date.parse(b.createdAtUtc) - Date.parse(a.createdAtUtc)).slice(0, 15);
  });
  readonly maxPage = computed(() => Math.max(1, Math.ceil(this.notifications.inboxTotal() / 15)));
  readonly busy = signal(false);
  readonly reading = signal<Set<string>>(new Set());
  readonly actionError = signal('');
  readonly format = kyivTime;
  readonly safeLink = notificationLink;
  constructor() {
    effect(() => { this.sessionIdentity(); this.openIds.set(new Set()); this.keepOpen.set(new Set()); this.held.set(new Map()); });
    this.notifications.openInbox();
    inject(DestroyRef).onDestroy(() => this.notifications.closeInbox());
  }
  setFilter(filter: 'all' | 'unread') {
    this.keepOpen.set(new Set()); this.held.set(new Map()); this.openIds.set(new Set());
    this.filter.set(filter);
    this.notifications.showInboxPage(1, filter === 'unread');
  }
  changePage(delta: number) {
    const page = this.notifications.inboxPage() + delta;
    if (page < 1 || page > this.maxPage() || this.notifications.loading()) return;
    this.keepOpen.set(new Set()); this.held.set(new Map()); this.openIds.set(new Set());
    this.notifications.showInboxPage(page, this.filter() === 'unread');
  }
  opened(event: Event, item: NotificationItem) {
    const open = (event.currentTarget as HTMLDetailsElement).open;
    this.openIds.update(ids => { const next = new Set(ids); if (open) next.add(item.id); else next.delete(item.id); return next; });
    if (open && this.filter() === 'unread') {
      this.keepOpen.update(ids => new Set(ids).add(item.id));
      this.held.update(items => new Map(items).set(item.id, item));
    }
    if (!open) { this.keepOpen.update(ids => { const next = new Set(ids); next.delete(item.id); return next; }); this.held.update(items => { const next = new Map(items); next.delete(item.id); return next; }); }
    if (open && !item.readAtUtc) this.read(item.id);
  }
  openLink(item: NotificationItem) { if (!item.readAtUtc) this.read(item.id); }
  read(id: string) {
    if (this.reading().has(id)) return;
    this.reading.update(ids => new Set(ids).add(id)); this.actionError.set('');
    this.notifications.markRead(id).pipe(finalize(() => this.reading.update(ids => { const next = new Set(ids); next.delete(id); return next; }))).subscribe({
      next: () => this.held.update(items => { const item = items.get(id); return item ? new Map(items).set(id, { ...item, readAtUtc: new Date().toISOString() }) : items; }),
      error: error => this.actionError.set(this.errorMessage(error)),
    });
  }
  readAll() {
    if (this.busy() || !this.notifications.unreadCount()) return;
    this.busy.set(true); this.actionError.set('');
    this.notifications.markAllRead().pipe(finalize(() => this.busy.set(false))).subscribe({ error: error => this.actionError.set(this.errorMessage(error)) });
  }
  private errorMessage(error: unknown) {
    return error instanceof HttpErrorResponse && (error.status === 401 || error.status === 403)
      ? t('Сесію завершено. Увійдіть знову.') : t('Не вдалося оновити сповіщення. Спробуйте ще раз.');
  }
}
