// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://console.test/"}
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { readdirSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';

beforeEach(() => { vi.resetModules(); localStorage.clear(); history.replaceState(null, '', '/console/user'); });
afterEach(() => { cleanup(); localStorage.clear(); });

async function open() {
  const { App } = await import('../src/app');
  await act(async () => { render(<App/>); });
}

it('starts in English, from left to right, and stores nothing', async () => {
  await open();
  expect(document.documentElement.lang).toBe('en');
  expect(document.documentElement.dir).toBe('ltr');
  expect(screen.getByRole('heading', { level: 1, name: 'Sign in to Confluxor' })).toBeTruthy();
  expect(localStorage.length).toBe(0);
});

it('switches the sign-in page to Arabic, right to left, and back', async () => {
  await open();
  fireEvent.click(screen.getByRole('button', { name: 'العربية' }));
  expect(document.documentElement.lang).toBe('ar');
  expect(document.documentElement.dir).toBe('rtl');
  expect(screen.getByRole('heading', { level: 1, name: 'تسجيل الدخول إلى Confluxor' })).toBeTruthy();
  expect(screen.getByRole('button', { name: 'تسجيل الدخول' })).toBeTruthy();
  expect(screen.getByRole('button', { name: 'الوضع الداكن' })).toBeTruthy();
  expect(document.title).toBe('نظرة عامة · Confluxor');
  fireEvent.click(screen.getByRole('button', { name: 'English' }));
  expect(document.documentElement.dir).toBe('ltr');
  expect(screen.getByRole('heading', { level: 1, name: 'Sign in to Confluxor' })).toBeTruthy();
  expect(localStorage.length).toBe(0);
});

it('keeps the chosen language for the next visit', async () => {
  localStorage.setItem('confluxor.language', 'ar');
  await open();
  expect(document.documentElement.dir).toBe('rtl');
  expect(screen.getByRole('button', { name: 'تسجيل الدخول' })).toBeTruthy();
});

it('has Arabic for every translated text and navigation name', async () => {
  const { arabic } = await import('../src/i18n-ar');
  const { modes, navigation } = await import('../src/routes');
  const source = resolve(__dirname, '../src');
  const texts = readdirSync(source, { recursive: true, encoding: 'utf8' }).filter(name => /\.tsx?$/.test(name))
    .flatMap(name => [...readFileSync(resolve(source, name), 'utf8').matchAll(/\bt\(\s*'((?:[^'\\]|\\.)*)'/g)].map(match => match[1]!));
  const names = [...Object.values(modes), ...Object.values(navigation).flat().map(item => item[1])];
  expect(texts.length).toBeGreaterThan(50);
  expect([...new Set([...texts, ...names])].filter(text => !arabic[text])).toEqual([]);
});

it('keeps code left to right and does not space Arabic letters apart', () => {
  const style = readFileSync(resolve(__dirname, '../src/style.css'), 'utf8');
  expect(style).toContain('code,pre{direction:ltr;unicode-bidi:isolate}');
  expect(style).toContain(':lang(ar){letter-spacing:0!important}');
});

it('keeps screens without Arabic text in English, left to right', async () => {
  const { setLanguage } = await import('../src/i18n');
  const { Untranslated } = await import('../src/untranslated');
  render(<Untranslated><p>English only</p></Untranslated>);
  const wrapper = screen.getByText('English only').parentElement!;
  expect(wrapper.getAttribute('dir')).toBeNull();
  act(() => setLanguage('ar'));
  expect([wrapper.getAttribute('dir'), wrapper.getAttribute('lang')]).toEqual(['ltr', 'en']);
});

it('offers the switch before sign-in, and afterwards only to readers who have Arabic', async () => {
  const { offersLanguage, setLanguage } = await import('../src/i18n');
  const languages = vi.spyOn(navigator, 'languages', 'get').mockReturnValue(['en-US']);
  expect([offersLanguage(false), offersLanguage(true)]).toEqual([true, false]);
  languages.mockReturnValue(['en-US', 'ar-EG']);
  expect(offersLanguage(true)).toBe(true);
  languages.mockReturnValue(['en-US']);
  setLanguage('ar');
  expect(offersLanguage(true)).toBe(true);
  languages.mockRestore();
});

it('uses the reference glossary terms for these labels', async () => {
  const { arabic } = await import('../src/i18n-ar');
  expect(arabic['Members & access']).toBe('الأعضاء والوصول');
  expect(arabic['Active']).toBe('نشط');
  expect(arabic['Retry identity check']).toBe('إعادة محاولة فحص الهوية');
  expect(arabic['Verify and retry creation']).toBe('التحقق وإعادة محاولة الإنشاء');
  expect(arabic['Select a workspace or enter its ID.']).toBe('حدّد مساحة عمل أو أدخل معرّفها.');
});
