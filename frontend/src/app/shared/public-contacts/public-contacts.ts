import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, inject, Injectable, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { API_BASE_URL } from '../../core/api-config';

interface PublicContactsData { phone: string | null; address: string | null; workingHours: string | null; }

export const unconfiguredPhone = 'Контактний телефон ще не налаштовано. Зверніться до персоналу сервісу особисто.';

export function formatPublicPhone(phone: string): string {
  return phone.replace(/^\+380(\d{2})(\d{3})(\d{2})(\d{2})$/, '+380 $1 $2 $3 $4');
}

@Injectable()
export class PublicContactInfo {
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  readonly contacts = signal<PublicContactsData | null>(null);
  readonly loading = signal(false);
  readonly failed = signal(false);

  constructor() { this.load(); }

  load(): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.failed.set(false);
    this.http.get<PublicContactsData>(`${API_BASE_URL}/public/contacts`).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: contacts => { this.contacts.set(contacts); this.loading.set(false); },
      error: () => { this.failed.set(true); this.loading.set(false); },
    });
  }
}

@Component({
  selector: 'app-public-contacts',
  providers: [PublicContactInfo],
  template: `
    @if (info.loading()) { <p>Завантажуємо контактні дані…</p> }
    @else if (info.failed()) {
      <p role="alert">Контактні дані тимчасово недоступні.</p>
      <button type="button" (click)="info.load()">Спробувати ще раз</button>
    } @else if (info.contacts(); as contact) {
      @if (contact.phone) { <p>Телефон: <a [href]="'tel:' + contact.phone">{{ contact.phone }}</a></p> }
      @else { <p>{{ unconfiguredPhone }}</p> }
      @if (!phoneOnly()) {
        @if (contact.address) { <p>Адреса: {{ contact.address }}</p> }
        @if (contact.workingHours) { <p>Години роботи: {{ contact.workingHours }}</p> }
      }
    }
  `,
  styles: `:host { display: block; overflow-wrap: anywhere; } a { color: inherit; text-decoration: underline; } button { cursor: pointer; font: inherit; }`,
})
export class PublicContacts {
  readonly phoneOnly = input(false);
  protected readonly info = inject(PublicContactInfo);
  protected readonly unconfiguredPhone = unconfiguredPhone;
}
