import { t } from './i18n/locale';
import { DOCUMENT } from '@angular/common';
import { effect, inject, Injectable, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterStateSnapshot, TitleStrategy } from '@angular/router';
import { landingFaviconUrl, PublicLanding } from './landing';

@Injectable()
export class SiteTitle extends TitleStrategy {
  private readonly landing = inject(PublicLanding);
  private readonly document = inject(DOCUMENT);
  private readonly title = inject(Title);
  private readonly section = signal<string | undefined>(undefined);

  constructor() {
    super();
    effect(() => this.setTitle());
    effect(() => {
      const url = landingFaviconUrl(this.landing.brand());
      this.document.getElementById('site-favicon')?.setAttribute('href', url);
    });
  }

  override updateTitle(snapshot: RouterStateSnapshot): void {
    const section = this.buildTitle(snapshot);
    this.section.set(section);
    this.setTitle();
    if (section) this.landing.ensureBrand();
  }

  private setTitle(): void {
    const section = this.section();
    const name = this.landing.name();
    this.title.setTitle(section ? `${t(section)} — ${name}` : name);
  }
}
