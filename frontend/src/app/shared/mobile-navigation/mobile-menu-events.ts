import { Injectable } from '@angular/core';
import { Subject } from 'rxjs';

/** Coordinates transient header panels without shifting focus back to the bell. */
@Injectable({ providedIn: 'root' })
export class MobileMenuEvents {
  readonly opened = new Subject<void>();
}
