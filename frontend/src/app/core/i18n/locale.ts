import { signal } from '@angular/core';

export type Language = 'uk' | 'ru';

const currentLanguage = signal<Language>('uk');
const messages = signal<Readonly<Record<string, string>>>({});
let loading: Promise<void> | undefined;

export function prepareLanguage(value: unknown): Promise<void> {
  if (value !== 'ru') return Promise.resolve();
  return loading ??= import('./ru').then(({ russian }) => { messages.set(russian); }).catch(error => {
    loading = undefined;
    throw error;
  });
}
export const language = currentLanguage.asReadonly();
export const displayLocale = () => language() === 'ru' ? 'ru-UA' : 'uk-UA';

export function setLanguage(value: unknown): void {
  currentLanguage.set(value === 'ru' ? 'ru' : 'uk');
}

/** Translate fixed system copy. Substitutions are displayed as supplied. */
export function t(message: string, ...values: unknown[]): string {
  const russian = language() === 'ru' ? messages() : null;
  const template = russian && Object.hasOwn(russian, message) ? russian[message] : message;
  return values.length ? template.replace(/\{(\d+)\}/g, (_, index) => String(values[Number(index)] ?? '')) : template;
}

/** Choose the authored translation without translating user data or old history. */
export function localizedText(ukrainian: string, translated: string | null | undefined): string {
  return language() === 'ru' && translated?.trim() ? translated : ukrainian;
}
