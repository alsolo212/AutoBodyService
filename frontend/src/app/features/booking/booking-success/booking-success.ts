import { t } from '../../../core/i18n/locale';
import { Component, inject } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { AccountHeader } from '../../appointments/account-shell/account-header';
import { PublicContacts } from '../../../shared/public-contacts/public-contacts';
import { formatInspection } from '../booking/booking';

@Component({ selector: 'app-booking-success', imports: [RouterLink, PublicContacts, AccountHeader], templateUrl: './booking-success.html', styleUrl: './booking-success.scss' })
export class BookingSuccess {
  protected readonly t = t;
  private readonly router = inject(Router);
  readonly inspectionStartUtc: string | null = this.router.currentNavigation()?.extras.state?.['inspectionStartUtc'] ?? history.state?.inspectionStartUtc ?? null;
  readonly format = formatInspection;
}
