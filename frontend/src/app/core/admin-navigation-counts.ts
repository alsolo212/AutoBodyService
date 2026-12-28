import { HttpClient } from '@angular/common/http';
import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router } from '@angular/router';
import { Subject, catchError, debounceTime, filter, fromEvent, merge, of, switchMap, timer } from 'rxjs';

interface NavigationCounts { workspace: number; orders: number; }

@Injectable({ providedIn: 'root' })
export class AdminDataChanges {
  readonly changed = new Subject<void>();
}

/** Scoped to the administrative shell so polling stops when it is closed. */
@Injectable()
export class AdminNavigationCounts {
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly router = inject(Router);
  private readonly changes = inject(AdminDataChanges);
  readonly counts = signal<NavigationCounts | null>(null);

  constructor() {
    merge(
      timer(0, 30000),
      this.changes.changed.pipe(debounceTime(150)),
      this.router.events.pipe(filter(event => event instanceof NavigationEnd)),
      fromEvent(window, 'focus'),
      fromEvent(window, 'online'),
    ).pipe(
      switchMap(() => this.http.get<NavigationCounts>('/api/admin/dashboard/navigation-counts').pipe(
        catchError(() => of(null)),
      )),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(counts => this.counts.set(counts));
  }
}
