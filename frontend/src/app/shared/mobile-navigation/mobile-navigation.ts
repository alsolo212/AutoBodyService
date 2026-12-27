import { t } from '../../core/i18n/locale';
import { Component, ElementRef, inject, signal, viewChild } from '@angular/core';
import { MobileMenuEvents } from './mobile-menu-events';

@Component({ selector: 'app-mobile-navigation', templateUrl: './mobile-navigation.html', styleUrl: './mobile-navigation.scss' })
export class MobileNavigation {
  protected readonly t = t;
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('menu');
  private readonly menuEvents = inject(MobileMenuEvents);
  readonly open = signal(false);
  show(): void { this.menuEvents.opened.next(); this.dialog().nativeElement.showModal(); this.open.set(true); }
  close(): void { this.dialog().nativeElement.close(); }
  followLink(event: MouseEvent): void {
    if (event.target instanceof Element && event.target.closest('a')) this.close();
  }
}
