import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { AdminDataChanges } from '../../core/admin-navigation-counts';
import { AuthService } from '../../core/auth';
import { NotificationRealtime } from '../../core/notification-realtime';
import { AdminShell } from './admin-shell';

describe('administrative navigation counts', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      imports: [AdminShell],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting(),
        { provide: AuthService, useValue: { session: signal({ roles: ['Admin'] }) } },
        { provide: NotificationRealtime, useValue: { history: signal([]), unreadCount: signal(0), loading: signal(false), loaded: signal(true), error: signal('') } },
      ],
    });
  });
  afterEach(() => { TestBed.inject(HttpTestingController).verify(); vi.useRealTimers(); });

  it('shows only nonzero counts on the two navigation entries and refreshes after a change', () => {
    const fixture = TestBed.createComponent(AdminShell);
    const http = TestBed.inject(HttpTestingController);
    fixture.detectChanges(); vi.advanceTimersByTime(0);
    http.expectOne('/api/admin/dashboard/navigation-counts').flush({ workspace: 0, orders: 0 });
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelectorAll('.sidebar__badge')).toHaveLength(0);

    TestBed.inject(AdminDataChanges).changed.next(); vi.advanceTimersByTime(150);
    http.expectOne('/api/admin/dashboard/navigation-counts').flush({ workspace: 5, orders: 2 });
    fixture.detectChanges();
    const links = [...fixture.nativeElement.querySelectorAll('.sidebar .admin-nav a')] as HTMLAnchorElement[];
    expect(links[0].querySelector('.sidebar__badge')?.textContent?.trim()).toBe('5');
    expect(links[1].querySelector('.sidebar__badge')?.textContent?.trim()).toBe('2');
    expect(links.slice(2).every(link => !link.querySelector('.sidebar__badge'))).toBe(true);
    expect([...links[0].children].map(child => child.textContent?.trim())).toEqual(['Робочий простір', '5']);
    expect([...links[1].children].map(child => child.textContent?.trim())).toEqual(['Замовлення', '2']);
    expect(links[0].getAttribute('aria-label')).toBe('Робочий простір, Потребує уваги: 5');
    expect(links[1].getAttribute('aria-label')).toBe('Замовлення, Потребує уваги: 2');

    window.dispatchEvent(new Event('focus'));
    http.expectOne('/api/admin/dashboard/navigation-counts').flush({ workspace: 0, orders: 1 });
    fixture.detectChanges();
    expect(links[0].querySelector('.sidebar__badge')).toBeNull();
    expect(links[1].querySelector('.sidebar__badge')?.textContent?.trim()).toBe('1');
    fixture.destroy();
  });
});
