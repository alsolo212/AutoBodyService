import { Component, input, linkedSignal, model } from '@angular/core';
import { t, type Language } from '../../../core/i18n/locale';

@Component({
  selector: 'app-contact-message-preview',
  template: `
    <p class="message" [attr.lang]="language()">{{ message() }}</p>
    <div class="actions">
      <label class="field">
        <span class="field__label">{{ t('Мова повідомлення') }}</span>
        <select class="field__input" [value]="language()" (change)="selectLanguage($event)">
          <option value="uk" lang="uk">Українська</option>
          <option value="ru" lang="ru">Русский</option>
        </select>
      </label>
      <button type="button" class="button button--secondary" (click)="copy()">{{ t('Копіювати текст') }}</button>
    </div>
    <p class="status" role="status">{{ copyStatus() }}</p>
  `,
  styles: `
    :host { display: block; min-width: 0; }
    .message { margin: 0 0 .75rem; padding: .85rem 1rem; background: var(--paper); border: 1px solid var(--line); border-radius: var(--radius); line-height: 1.55; overflow-wrap: anywhere; }
    .actions { display: flex; flex-wrap: wrap; align-items: flex-end; gap: .75rem; }
    .field { flex: 1 1 10rem; max-width: 17rem; }
    .status { margin: .5rem 0 0; }
    .status:empty { margin: 0; }
    @media (max-width: 480px) { .field { flex-basis: 100%; max-width: none; } .actions .button { width: 100%; } }
  `,
})
export class ContactMessagePreview {
  protected readonly t = t;
  readonly message = input.required<string>();
  readonly language = model<Language>('uk');
  protected readonly copyStatus = linkedSignal({ source: this.message, computation: () => '' });
  private copyRequest = 0;

  selectLanguage(event: Event) {
    this.copyStatus.set('');
    this.language.set((event.target as HTMLSelectElement).value === 'ru' ? 'ru' : 'uk');
  }

  async copy() {
    const request = ++this.copyRequest;
    const message = this.message();
    let status: string;
    try {
      await navigator.clipboard.writeText(message);
      status = t('Скопійовано.');
    } catch {
      status = t('Не вдалося скопіювати. Виділіть текст і скопіюйте вручну.');
    }
    if (request === this.copyRequest && message === this.message()) this.copyStatus.set(status);
  }
}
