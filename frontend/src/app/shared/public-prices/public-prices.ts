import { t } from '../../core/i18n/locale';
import { HttpClient } from '@angular/common/http';
import { afterNextRender, Component, DestroyRef, inject, Injector, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize } from 'rxjs';
import { API_BASE_URL } from '../../core/api-config';

import { localizedText } from '../../core/i18n/locale';

interface PublicPrice { id: string; name: string; description: string; nameRu?: string | null; descriptionRu?: string | null; priceExact: string; currency: string; isFrom: boolean; }

@Component({ selector: 'app-public-prices', templateUrl: './public-prices.html', styleUrl: './public-prices.scss' })
export class PublicPrices {
  protected readonly t = t;
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  readonly loaded = output<void>();
  readonly items = signal<PublicPrice[]>([]);
  readonly loading = signal(false);
  readonly failed = signal(false);
  constructor() { this.load(); }
  load() {
    if (this.loading()) return;
    this.loading.set(true); this.failed.set(false);
    this.http.get<PublicPrice[]>(`${API_BASE_URL}/prices`).pipe(
      finalize(() => { this.loading.set(false); if (!this.destroyRef.destroyed) afterNextRender(() => this.loaded.emit(), { injector: this.injector }); }), takeUntilDestroyed(this.destroyRef),
    ).subscribe({ next: items => this.items.set(items), error: () => { this.items.set([]); this.failed.set(true); } });
  }
  readonly localizedText = localizedText;
  amount(item: PublicPrice) { return `${item.isFrom ? t('від ') : ''}${item.priceExact.replace('.', ',')} ₴`; }
}
