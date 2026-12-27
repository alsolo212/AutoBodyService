import { t } from '../../core/i18n/locale';
import { Component, computed, inject, input } from '@angular/core';
import { LandingBrand, PublicLanding } from '../../core/landing';

@Component({
  selector: 'app-brand-name',
  template: `
    <span class="brand-name"><span [class.brand-name__green]="greenFirst()">{{ first() }}</span>@if (second(); as suffix) {<span [class.brand-name__green]="value().style === 'darkGreen'">{{ suffix }}</span>}</span>
    @if (showTagline() && value().tagline) {
      <small class="brand-tagline" [attr.aria-hidden]="homeLink() || null">{{ value().tagline }}</small>
    }
    @if (homeLink()) { <span class="home-label"> {{ t('— головна') }}</span> }
  `,
  styles: `
    :host { display: block; min-width: 0; color: var(--ink); overflow-wrap: anywhere; }
    .brand-name { display: block; font-size: 1.05rem; font-weight: 800; letter-spacing: -.03em; line-height: 1.08; }
    .brand-name__green { color: #587a2a; }
    .brand-tagline { display: block; margin-top: .35rem; font-size: .51rem; letter-spacing: .075em; font-weight: 700; line-height: 1.25; color: var(--muted); }
    .home-label { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
    @media (max-width: 560px) { .brand-tagline { font-size: .45rem; } }
  `,
})
export class BrandName {
  protected readonly t = t;
  private readonly published = inject(PublicLanding);
  readonly brand = input<LandingBrand>();
  readonly showTagline = input(true);
  readonly homeLink = input(false);
  readonly value = computed(() => this.brand() ?? this.published.brand());
  private readonly splitAt = computed(() => {
    const { nameWords, style } = this.value();
    return style === 'darkGreen' || style === 'greenDark' ? Math.ceil(nameWords.length / 2) : nameWords.length;
  });
  readonly first = computed(() => this.value().nameWords.slice(0, this.splitAt()).join(''));
  readonly second = computed(() => this.value().nameWords.slice(this.splitAt()).join(''));
  readonly greenFirst = computed(() => this.value().style === 'green' || this.value().style === 'greenDark');
}
