import { Component, computed, input, signal } from '@angular/core';

@Component({
  selector: 'app-landing-photo',
  template: `
    <div class="photo" [class]="'photo--' + variant()">
      <div class="photo__surface">
        @if (visibleUrl(); as source) {
          <img [src]="source" [alt]="alt()" [attr.loading]="variant() === 'hero' ? 'eager' : 'lazy'"
            [attr.fetchpriority]="variant() === 'hero' ? 'high' : null" decoding="async"
            [style.object-position]="position()" (error)="failedUrl.set(source)">
        }
      </div>
    </div>
  `,
  styleUrl: './landing-photo.scss',
})
export class LandingPhoto {
  readonly variant = input.required<'hero' | 'about' | 'contacts'>();
  readonly url = input<string | null>(null);
  readonly positionX = input(50);
  readonly positionY = input(50);
  readonly alt = input('');
  protected readonly failedUrl = signal<string | null>(null);
  protected readonly visibleUrl = computed(() => this.url() === this.failedUrl() ? null : this.url());
  protected readonly position = computed(() => `${this.positionX()}% ${this.positionY()}%`);
}
