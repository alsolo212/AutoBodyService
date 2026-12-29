import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { AuthService } from './auth';
import { NOTIFICATION_HUB_FACTORY, NotificationItem, NotificationRealtime } from './notification-realtime';

const mock: { connections: any[] } = { connections: [] };
function createConnection() {
  const handlers: Record<string, (...args: any[]) => void> = {};
  const connection = {
    handlers, on: (name: string, callback: (...args: any[]) => void) => handlers[name] = callback,
    onreconnecting: (callback: (...args: any[]) => void) => handlers['reconnecting'] = callback,
    onreconnected: (callback: (...args: any[]) => void) => handlers['reconnected'] = callback,
    onclose: (callback: (...args: any[]) => void) => handlers['closed'] = callback,
    state: 'Disconnected', start: vi.fn(), stop: vi.fn(),
  };
  connection.start.mockImplementation(async () => { connection.state = 'Connected'; });
  connection.stop.mockImplementation(async () => { connection.state = 'Disconnected'; });
  mock.connections.push(connection); return connection as unknown as import('@microsoft/signalr').HubConnection;
}

const user = { name: 'Клієнт', phone: '+380000000001', roles: ['User'], mustChangePassword: false };
const item = (id: string, date: string, readAtUtc: string | null = null): NotificationItem => ({ id, type: 'AppointmentCreated', title: id, message: 'Текст', createdAtUtc: date, readAtUtc, link: null });

describe('NotificationRealtime', () => {
  let service: NotificationRealtime; let auth: AuthService; let http: HttpTestingController;
  beforeEach(() => {
    mock.connections.length = 0;
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), { provide: NOTIFICATION_HUB_FACTORY, useValue: createConnection }] });
    auth = TestBed.inject(AuthService); http = TestBed.inject(HttpTestingController); service = TestBed.inject(NotificationRealtime);
  });
  afterEach(() => { http.verify(); TestBed.resetTestingModule(); });
  async function signIn() {
    auth.session.set(user); TestBed.tick();
    http.expectOne('/api/notifications').flush([]);
    await Promise.resolve();
    http.expectOne('/api/notifications').flush([]);
  }
  it('deduplicates and orders persisted history after a hub signal', async () => {
    await signIn();
    mock.connections[0].handlers['NotificationsChanged']();
    http.expectOne('/api/notifications').flush([item('older', '2030-01-01T00:00:00Z'), item('newer', '2030-01-02T00:00:00Z'), item('older', '2030-01-01T00:00:00Z')]);
    expect(service.history().map(x => x.id)).toEqual(['newer', 'older']); expect(service.unreadCount()).toBe(2);
    mock.connections[0].handlers['NotificationsChanged']();
    http.expectOne('/api/notifications').flush([item('older', '2030-01-01T00:00:00Z'), item('newer', '2030-01-02T00:00:00Z')]);
    expect(service.history()).toHaveLength(2);
  });
  it('switches already loaded bilingual notifications and keeps legacy text', async () => {
    await signIn();
    const legacy = item('старе', '2030-01-01T00:00:00Z');
    const newer = { ...item('нове', '2030-01-02T00:00:00Z'), titleRu: 'новое', messageRu: 'Сообщение' };
    mock.connections[0].handlers['NotificationsChanged']();
    http.expectOne('/api/notifications').flush([newer, legacy]);
    expect(service.history().map(entry => entry.title)).toEqual(['нове', 'старе']);
    try {
      auth.applySavedLanguage('ru', auth.sessionVersion());
      expect(service.history().map(entry => entry.title)).toEqual(['новое', 'старе']);
      expect(service.history().map(entry => entry.message)).toEqual(['Сообщение', 'Текст']);
      expect(service.unreadCount()).toBe(2);
      http.expectNone('/api/notifications');
    } finally {
      auth.applySavedLanguage('uk', auth.sessionVersion());
    }
  });
  it('loads a bounded inbox page while keeping recent notifications and the global unread count', async () => {
    await signIn(); service.openInbox();
    http.expectOne('/api/notifications').flush([item('latest', '2030-01-03T00:00:00Z')], { headers: { 'X-Total-Count': '32', 'X-Unread-Count': '22' } });
    expect(service.inboxTotal()).toBe(32); expect(service.unreadCount()).toBe(22);
    service.showInboxPage(2, false);
    http.expectOne('/api/notifications').flush([item('latest', '2030-01-03T00:00:00Z')], { headers: { 'X-Total-Count': '32', 'X-Unread-Count': '22' } });
    const older = http.expectOne(req => req.url === '/api/notifications' && req.params.get('page') === '2');
    expect(older.request.params.get('pageSize')).toBe('15');
    older.flush([item('older', '2030-01-01T00:00:00Z')], { headers: { 'X-Total-Count': '32', 'X-Unread-Count': '22' } });
    expect(service.history().map(x => x.id)).toEqual(['latest']);
    expect(service.inboxItems().map(x => x.id)).toEqual(['older']);
    expect(service.unreadCount()).toBe(22);
    service.showInboxPage(1, true);
    http.expectOne('/api/notifications').flush([item('latest', '2030-01-03T00:00:00Z')], { headers: { 'X-Total-Count': '32', 'X-Unread-Count': '22' } });
    http.expectOne(req => req.url === '/api/notifications' && req.params.get('unread') === 'true').flush([item('unread', '2030-01-02T00:00:00Z')], { headers: { 'X-Total-Count': '22', 'X-Unread-Count': '22' } });
    expect(service.inboxTotal()).toBe(22); expect(service.inboxItems()[0].id).toBe('unread');
    service.closeInbox();
  });
  it('revalidates on reconnect and performs a single REST catch-up', async () => {
    await signIn(); const hub = mock.connections[0];
    hub.handlers['reconnecting'](); http.expectOne('/api/auth/session').flush(user);
    hub.handlers['reconnected'](); http.expectOne('/api/auth/session').flush(user);
    http.expectOne('/api/notifications').flush([item('missed', '2030-01-01T00:00:00Z')]);
    expect(service.history().map(x => x.id)).toEqual(['missed']);
    http.expectNone('/api/notifications');
  });
  it('clears and disconnects on logout, forbidden session and role changes', async () => {
    await signIn(); const first = mock.connections[0];
    auth.session.set({ ...user, roles: ['Admin'] }); TestBed.tick();
    expect(first.stop).toHaveBeenCalledOnce();
    http.expectOne('/api/notifications').flush([]); await Promise.resolve(); http.expectOne('/api/notifications').flush([]);
    const second = mock.connections[1]; second.handlers['reconnecting']();
    http.expectOne('/api/auth/session').flush(null, { status: 401, statusText: 'Unauthorized' }); TestBed.tick();
    expect(second.stop).toHaveBeenCalledOnce(); expect(auth.session()).toBeNull(); expect(service.history()).toEqual([]);
    auth.session.set(user); TestBed.tick(); http.expectOne('/api/notifications').flush([]); await Promise.resolve(); http.expectOne('/api/notifications').flush([]);
    const third = mock.connections[2]; auth.session.set(null); TestBed.tick(); expect(third.stop).toHaveBeenCalledOnce();
  });
  it('clears former administrative history and cancels stale responses on role and account changes', async () => {
    const admin = { ...user, roles: ['User', 'Admin'] };
    auth.session.set(admin); TestBed.tick();
    http.expectOne('/api/notifications').flush([item('admin-only', '2030-01-02T00:00:00Z'), item('personal', '2030-01-01T00:00:00Z')]);
    await Promise.resolve();
    http.expectOne('/api/notifications').flush([item('admin-only', '2030-01-02T00:00:00Z'), item('personal', '2030-01-01T00:00:00Z')]);
    expect(service.unreadCount()).toBe(2);
    const first = mock.connections[0]; first.handlers['NotificationsChanged']();
    const stale = http.expectOne('/api/notifications');
    auth.session.set(user); TestBed.tick();
    expect(stale.cancelled).toBe(true); expect(first.stop).toHaveBeenCalledOnce();
    expect(service.history()).toEqual([]); expect(service.unreadCount()).toBe(0);
    http.expectOne('/api/notifications').flush([item('personal', '2030-01-01T00:00:00Z')]);
    await Promise.resolve(); http.expectOne('/api/notifications').flush([item('personal', '2030-01-01T00:00:00Z')]);
    expect(service.history().map(value => value.id)).toEqual(['personal']); expect(service.unreadCount()).toBe(1);
    auth.session.set({ ...user, phone: '+380000000002' }); TestBed.tick();
    expect(service.history()).toEqual([]); expect(service.unreadCount()).toBe(0);
    http.expectOne('/api/notifications').flush([]); await Promise.resolve(); http.expectOne('/api/notifications').flush([]);
  });
  it('checks a clean server close and stops when the cookie has been revoked', async () => {
    await signIn(); const hub = mock.connections[0]; hub.state = 'Disconnected'; hub.handlers['closed']();
    http.expectOne('/api/auth/session').flush(null, { status: 401, statusText: 'Unauthorized' }); TestBed.tick();
    expect(auth.session()).toBeNull(); expect(hub.stop).toHaveBeenCalledOnce(); expect(service.history()).toEqual([]);
  });
  it('revalidates immediately and delays the new connection after a clean close', async () => {
    await signIn();
    vi.useFakeTimers();
    try {
      const hub = mock.connections[0]; hub.state = 'Disconnected'; hub.handlers['closed']();
      http.expectOne('/api/auth/session').flush(user);
      expect(mock.connections).toHaveLength(2);
      expect(mock.connections[1].start).not.toHaveBeenCalled();
      await vi.advanceTimersByTimeAsync(4000);
      http.expectOne('/api/notifications').flush([item('restored', '2030-01-01T00:00:00Z')]);
      expect(service.history()[0].id).toBe('restored');
    } finally {
      vi.useRealTimers();
    }
  });
  it('preserves the session during a network failure and accepts a later valid cookie', async () => {
    await signIn(); const hub = mock.connections[0];
    hub.handlers['reconnecting'](); http.expectOne('/api/auth/session').error(new ProgressEvent('error'));
    expect(auth.session()).toEqual(user);
    hub.handlers['reconnected'](); http.expectOne('/api/auth/session').flush(user);
    http.expectOne('/api/notifications').flush([item('restored', '2030-01-01T00:00:00Z')]);
    expect(service.history()[0].id).toBe('restored');
  });
  it('keeps a password-changing session through stamp rotation and revalidates the refreshed cookie', async () => {
    await signIn(); const hub = mock.connections[0];
    auth.changePassword('old-password', 'new-password').subscribe();
    expect(hub.stop).toHaveBeenCalledOnce();
    http.expectOne('/api/auth/antiforgery').flush(null); const changing = http.expectOne('/api/auth/change-password');
    hub.handlers['reconnecting'](); http.expectNone('/api/auth/session');
    changing.flush(null);
    expect(auth.session()).toEqual(user);
    http.expectOne('/api/auth/session').flush(user); await Promise.resolve();
    http.expectOne('/api/notifications').flush([item('secure', '2030-01-01T00:00:00Z')]);
    expect(service.history()[0].id).toBe('secure');
  });
  it('does not restore a logged-out account from a late session response', async () => {
    await signIn(); const hub = mock.connections[0];
    hub.handlers['reconnecting'](); const old = http.expectOne('/api/auth/session');
    auth.session.set(null); TestBed.tick(); expect(old.cancelled).toBe(true);
    expect(auth.session()).toBeNull(); expect(service.history()).toEqual([]);
  });
  it('ignores a session response arriving immediately after revocation', async () => {
    await signIn(); const hub = mock.connections[0];
    hub.handlers['reconnecting'](); const old = http.expectOne('/api/auth/session');
    auth.invalidateSession(); old.flush(user);
    expect(auth.session()).toBeNull();
    TestBed.tick(); expect(service.history()).toEqual([]); expect(hub.stop).toHaveBeenCalledOnce();
  });
  it('does not invalidate a new session when an old notification action fails', async () => {
    await signIn();
    service.markAllRead().subscribe({ error: () => {} });
    http.expectOne('/api/auth/antiforgery').flush(null);
    const old = http.expectOne('/api/notifications/read-all');
    auth.invalidateSession();
    const nextUser = { ...user, phone: '+380000000002' };
    auth.session.set(nextUser);
    old.flush(null, { status: 401, statusText: 'Unauthorized' });
    expect(auth.session()).toEqual(nextUser);
    TestBed.tick(); http.expectOne('/api/notifications').flush([]);
    await Promise.resolve(); http.expectOne('/api/notifications').flush([]);
  });
  it('uses antiforgery for read operations and refreshes only after success', async () => {
    await signIn(); service.markRead('id/unsafe').subscribe();
    http.expectOne('/api/auth/antiforgery').flush(null);
    const read = http.expectOne('/api/notifications/id%2Funsafe/read'); expect(read.request.method).toBe('PATCH'); read.flush(null);
    http.expectOne('/api/notifications').flush([item('one', '2030-01-01T00:00:00Z', '2030-01-01T01:00:00Z')]);
    expect(service.unreadCount()).toBe(0);
    service.markAllRead().subscribe(); http.expectOne('/api/auth/antiforgery').flush(null);
    const all = http.expectOne('/api/notifications/read-all'); expect(all.request.method).toBe('POST'); all.flush(null);
    http.expectOne('/api/notifications').flush([]); expect(service.history()).toEqual([]);
  });
  it('shares concurrent reads for the same notification and permits retry after an error', async () => {
    await signIn(); let errors = 0;
    service.markRead('same').subscribe({ error: () => errors++ });
    service.markRead('same').subscribe({ error: () => errors++ });
    http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/notifications/same/read').flush(null, { status: 503, statusText: 'Unavailable' });
    expect(errors).toBe(2); http.expectNone('/api/notifications');
    service.markRead('same').subscribe(); http.expectOne('/api/auth/antiforgery').flush(null);
    http.expectOne('/api/notifications/same/read').flush(null); http.expectOne('/api/notifications').flush([]);
  });
  it('does not send an old notification read after the account changes', async () => {
    await signIn(); let failed = false;
    service.markRead('old').subscribe({ error: () => { failed = true; } });
    const token = http.expectOne('/api/auth/antiforgery');
    auth.invalidateSession(); auth.session.set({ ...user, phone: '+380000000002' });
    token.flush(null); expect(failed).toBe(true); http.expectNone('/api/notifications/old/read');
    TestBed.tick(); http.expectOne('/api/notifications').flush([]); await Promise.resolve(); http.expectOne('/api/notifications').flush([]);
  });
});
