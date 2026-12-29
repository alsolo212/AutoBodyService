import { t } from './i18n/locale';
import { HttpClient, HttpErrorResponse, HttpResponse } from '@angular/common/http';
import { localizedText } from './i18n/locale';
import { computed, DestroyRef, Injectable, InjectionToken, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HubConnection, HubConnectionBuilder, HubConnectionState, HttpTransportType, LogLevel } from '@microsoft/signalr';
import { Observable, Subject, Subscription, catchError, finalize, forkJoin, map, of, shareReplay, switchMap, tap, throwError } from 'rxjs';
import { AuthService, AuthSession } from './auth';

function accountKey(session: AuthSession | null): string | null {
  return session && !session.mustChangePassword ? `${session.phone}|${[...session.roles].sort().join(',')}` : null;
}

function reconnectDelay(attempt: number): number {
  return Math.min(30_000, 2000 * 2 ** Math.min(attempt, 4)) + Math.random() * 2000;
}

export interface NotificationItem {
  id: string;
  type: string;
  title: string;
  message: string;
  titleRu?: string | null;
  messageRu?: string | null;
  createdAtUtc: string;
  readAtUtc: string | null;
  link: string | null;
  appointmentLabel?: string | null;
}

function localizeNotification(item: NotificationItem): NotificationItem {
  return { ...item, title: localizedText(item.title, item.titleRu), message: localizedText(item.message, item.messageRu) };
}

export const NOTIFICATION_HUB_FACTORY = new InjectionToken<() => HubConnection>('notification hub factory', {
  providedIn: 'root',
  factory: () => () => new HubConnectionBuilder()
    .withUrl('/hubs/notifications', { transport: HttpTransportType.WebSockets, skipNegotiation: true })
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: ({ previousRetryCount }) => reconnectDelay(previousRetryCount) })
    .configureLogging(LogLevel.None)
    .build(),
});

@Injectable({ providedIn: 'root' })
export class NotificationRealtime {
  private readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly createConnection = inject(NOTIFICATION_HUB_FACTORY);
  private readonly refreshRequests = new Subject<number>();
  private readonly items = signal<NotificationItem[]>([]);
  readonly history = computed(() => this.items().map(localizeNotification));
  readonly unreadCount = signal(0);
  private readonly inbox = signal<NotificationItem[]>([]);
  readonly inboxItems = computed(() => this.inbox().map(localizeNotification));
  readonly inboxTotal = signal(0);
  readonly inboxPage = signal(1);
  private inboxUnread = false;
  private inboxActive = false;
  readonly loading = signal(false);
  readonly loaded = signal(false);
  readonly error = signal('');
  private connection: HubConnection | null = null;
  private sessionCheck: Subscription | null = null;
  private account: string | null = null;
  private generation = 0;
  private readonly pendingReads = new Map<string, Observable<void>>();

  constructor() {
    this.refreshRequests.pipe(switchMap(generation => {
      if (this.account === null || generation !== this.generation || this.auth.passwordChanging()) return of(null);
      this.loading.set(true); this.error.set('');
      const passwordRevision = this.auth.passwordChangeRevision();
      const sessionRevision = this.auth.sessionVersion();
      const page = this.inboxPage();
      const unread = this.inboxUnread;
      const recent = this.http.get<NotificationItem[]>('/api/notifications', { observe: 'response' });
      const current = this.inboxActive && (page !== 1 || unread)
        ? this.http.get<NotificationItem[]>('/api/notifications', { observe: 'response', params: { page, pageSize: 15, ...(unread ? { unread: true } : {}) } }) : null;
      return (current ? forkJoin({ recent, current }) : recent.pipe(map(response => ({ recent: response, current: response })))).pipe(
        map(responses => ({ ...responses, generation, passwordRevision, sessionRevision, page, unread })),
        catchError((error: HttpErrorResponse) => {
          if (generation === this.generation && sessionRevision === this.auth.sessionVersion()) {
            if (error.status === 401 || error.status === 403) {
              if (this.auth.passwordChanging() || passwordRevision !== this.auth.passwordChangeRevision()) return of(null);
              this.items.set([]); this.inbox.set([]); this.unreadCount.set(0); this.auth.invalidateSession();
              this.error.set(t('Сесію завершено. Увійдіть знову.'));
            } else this.error.set(t('Не вдалося завантажити сповіщення. Спробуйте ще раз.'));
          }
          return of(null);
        }),
        finalize(() => { if (generation === this.generation) this.loading.set(false); }),
      );
    }), takeUntilDestroyed(this.destroyRef)).subscribe(result => {
      if (!result || result.generation !== this.generation || result.passwordRevision !== this.auth.passwordChangeRevision() || result.sessionRevision !== this.auth.sessionVersion() || this.account === null) return;
      const sort = (response: HttpResponse<NotificationItem[]>) => {
        const unique = new Map((response.body ?? []).map(item => [item.id, item]));
        return [...unique.values()].sort((a, b) => Date.parse(b.createdAtUtc) - Date.parse(a.createdAtUtc));
      };
      // Stable sorting preserves the server's tie-break order for equal millisecond timestamps.
      const recent = sort(result.recent);
      const current = sort(result.current);
      this.items.set(recent);
      this.unreadCount.set(Number(result.recent.headers.get('X-Unread-Count') ?? recent.filter(item => item.readAtUtc === null).length));
      const total = Number(result.current.headers.get('X-Total-Count') ?? current.length);
      this.inboxTotal.set(total);
      const maxPage = Math.max(1, Math.ceil(total / 15));
      if (result.page > maxPage) { this.inboxPage.set(maxPage); this.refresh(); return; }
      this.inbox.set(current);
      this.loaded.set(true);
    });
    effect(() => {
      const session = this.auth.session();
      const account = accountKey(session);
      if (account === this.account) return;
      this.account = account;
      const generation = ++this.generation;
      const previous = this.connection;
      this.connection = null;
      this.sessionCheck?.unsubscribe();
      this.items.set([]); this.inbox.set([]); this.inboxTotal.set(0); this.unreadCount.set(0); this.inboxPage.set(1); this.loading.set(false); this.loaded.set(false); this.error.set('');
      this.refreshRequests.next(generation);
      if (previous) void previous.stop();
      if (account && !this.auth.passwordChanging()) void this.connect(generation);
    });
    this.auth.passwordChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(phase => {
      if (phase === 'start') {
        ++this.generation;
        this.sessionCheck?.unsubscribe();
        const previous = this.connection;
        this.connection = null;
        this.refreshRequests.next(this.generation);
        this.loading.set(false);
        if (previous) void previous.stop();
      } else if (this.account !== null) this.revalidate(this.generation, true, true);
    });
    const online = () => { if (this.account !== null) this.revalidate(this.generation, false, true); };
    window.addEventListener('online', online);
    this.destroyRef.onDestroy(() => { window.removeEventListener('online', online); ++this.generation; void this.connection?.stop(); });
  }

  refresh(): void { if (this.account !== null && !this.auth.passwordChanging()) this.refreshRequests.next(this.generation); }

  openInbox(): void { this.inboxActive = true; this.inboxUnread = false; this.inboxPage.set(1); this.inbox.set(this.items()); this.inboxTotal.set(0); this.loaded.set(false); this.refresh(); }
  closeInbox(): void { this.inboxActive = false; this.inboxUnread = false; this.inboxPage.set(1); }
  showInboxPage(page: number, unread: boolean): void {
    this.inboxUnread = unread;
    this.inboxPage.set(page);
    this.loaded.set(false);
    this.refresh();
  }

  markRead(id: string): Observable<void> {
    const passwordRevision = this.auth.passwordChangeRevision();
    const sessionRevision = this.auth.sessionVersion();
    const account = accountKey(this.auth.session());
    const key = `${sessionRevision}|${passwordRevision}|${account}|${id}`;
    const pending = this.pendingReads.get(key);
    if (pending) return pending;
    const request = this.http.get<void>('/api/auth/antiforgery').pipe(
      switchMap(() => sessionRevision === this.auth.sessionVersion() && passwordRevision === this.auth.passwordChangeRevision() && account !== null && account === accountKey(this.auth.session())
        ? this.http.patch<void>(`/api/notifications/${encodeURIComponent(id)}/read`, null)
        : throwError(() => new Error('Session changed before marking notification read.'))),
      tap(() => this.refresh()),
      catchError(error => this.handleActionError(error, passwordRevision, sessionRevision)),
      finalize(() => this.pendingReads.delete(key)),
      shareReplay({ bufferSize: 1, refCount: false }),
    );
    this.pendingReads.set(key, request);
    return request;
  }

  markAllRead(): Observable<void> {
    const passwordRevision = this.auth.passwordChangeRevision();
    const sessionRevision = this.auth.sessionVersion();
    return this.http.get<void>('/api/auth/antiforgery').pipe(
      switchMap(() => this.http.post<void>('/api/notifications/read-all', null)),
      tap(() => this.refresh()),
      catchError(error => this.handleActionError(error, passwordRevision, sessionRevision)),
    );
  }

  private handleActionError(error: unknown, passwordRevision: number, sessionRevision: number): Observable<never> {
    if (error instanceof HttpErrorResponse && sessionRevision === this.auth.sessionVersion() && !this.auth.passwordChanging() && passwordRevision === this.auth.passwordChangeRevision() && (error.status === 401 || error.status === 403)) this.auth.invalidateSession();
    return throwError(() => error);
  }

  private revalidate(generation: number, sync = false, resume = false, resumeDelay = 0): void {
    if (this.auth.passwordChanging()) return;
    const passwordRevision = this.auth.passwordChangeRevision();
    const sessionRevision = this.auth.sessionVersion();
    const languageRevision = this.auth.languageVersion();
    this.sessionCheck?.unsubscribe();
    this.sessionCheck = this.http.get<AuthSession>('/api/auth/session').subscribe({
      next: session => {
        if (generation !== this.generation || passwordRevision !== this.auth.passwordChangeRevision() || sessionRevision !== this.auth.sessionVersion()) return;
        this.auth.acceptSession(session, languageRevision);
        if (accountKey(session) !== this.account) return;
        if (resume && (!this.connection || this.connection.state === HubConnectionState.Disconnected)) { void this.connect(generation, resumeDelay); return; }
        if (sync) this.refresh();
      },
      error: (error: HttpErrorResponse) => {
        if (generation === this.generation && sessionRevision === this.auth.sessionVersion() && !this.auth.passwordChanging() && passwordRevision === this.auth.passwordChangeRevision() && (error.status === 401 || error.status === 403)) this.auth.invalidateSession();
      },
    });
  }

  private async connect(generation: number, initialDelay = 0): Promise<void> {
    const connection = this.createConnection();
    this.connection = connection;
    connection.on('NotificationsChanged', () => { if (generation === this.generation) this.refresh(); });
    connection.onreconnecting(() => { if (generation === this.generation) this.revalidate(generation); });
    connection.onreconnected(() => { if (generation === this.generation) this.revalidate(generation, true); });
    // SignalR can close cleanly without entering automatic reconnect (for example,
    // a server-side session revocation). Verify the cookie before starting again.
    connection.onclose(() => {
      if (generation === this.generation && this.connection === connection) this.revalidate(generation, false, true, reconnectDelay(0));
    });
    if (initialDelay > 0) await new Promise(resolve => setTimeout(resolve, initialDelay));
    let failedAttempts = 0;
    while (generation === this.generation && this.connection === connection) {
      try {
        await connection.start();
        if (generation !== this.generation || this.connection !== connection) { await connection.stop(); return; }
        this.refresh();
        return;
      } catch {
        if (failedAttempts === 0 && generation === this.generation) this.revalidate(generation);
        await new Promise(resolve => setTimeout(resolve, reconnectDelay(failedAttempts++)));
      }
    }
  }
}
