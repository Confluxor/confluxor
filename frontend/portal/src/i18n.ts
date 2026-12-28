import { useSyncExternalStore } from 'react';
import { arabic } from './i18n-ar';

// English is the source text and the lookup key. A text with no translation stays English.
export type Language = 'en' | 'ar';
const storageKey = 'confluxor.language';
const listeners = new Set<() => void>();

function stored(): Language {
  try { return localStorage.getItem(storageKey) === 'ar' ? 'ar' : 'en'; } catch { return 'en'; }
}
let current = stored();
function apply() {
  document.documentElement.lang = current;
  document.documentElement.dir = current === 'ar' ? 'rtl' : 'ltr';
}
apply();

export function t(text: string, values?: Record<string, string | number>): string {
  const found = current === 'ar' && Object.hasOwn(arabic, text) ? arabic[text]! : text;
  return values ? found.replace(/\{(\w+)\}/g, (match, name: string) => String(values[name] ?? match)) : found;
}
export function setLanguage(next: Language) {
  current = next;
  try {
    if (next === 'en') localStorage.removeItem(storageKey);
    else localStorage.setItem(storageKey, next);
  } catch { /* The choice then lasts for this visit only. */ }
  apply();
  listeners.forEach(listener => listener());
}
export function useLanguage() {
  return useSyncExternalStore(listener => { listeners.add(listener); return () => listeners.delete(listener); }, () => current);
}
/** The switch is offered before sign-in, and afterwards to readers who have Arabic. */
export function offersLanguage(signedIn: boolean) {
  return !signedIn || current === 'ar' || navigator.languages.some(language => language.toLowerCase().startsWith('ar'));
}
