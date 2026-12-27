import { t } from '../../../../core/i18n/locale';
import { Component, input, output } from '@angular/core';

@Component({ selector: 'app-dashboard-pager', templateUrl: './dashboard-pager.html', styleUrl: './dashboard-pager.scss' })
export class DashboardPager {
  protected readonly t = t;
  readonly label = input.required<string>();
  readonly offset = input.required<number>();
  readonly count = input.required<number>();
  readonly hasMore = input.required<boolean>();
  readonly loading = input.required<boolean>();
  readonly error = input.required<string>();
  readonly retryOffset = input.required<number>();
  readonly requested = output<number>();
  previous() { this.requested.emit(Math.max(0, this.offset() - 3)); }
  next() { this.requested.emit(this.offset() + 3); }
}
