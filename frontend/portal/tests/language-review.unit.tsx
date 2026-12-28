// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://console.test/"}
import { act, cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';

beforeEach(() => { vi.resetModules(); localStorage.clear(); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

it('shows a stored message in the language chosen after it was stored', async () => {
  const { setLanguage, t } = await import('../src/i18n');
  const { Feedback } = await import('../src/ui');
  act(() => setLanguage('ar'));
  const error = new Error(t('Session expired. Sign in again.'));
  render(<Feedback error={error}/>);
  act(() => setLanguage('en'));
  expect(screen.getByRole('alert').textContent).toBe('Session expired. Sign in again.');
  act(() => setLanguage('ar'));
  expect(screen.getByRole('alert').textContent).toBe(t('Session expired. Sign in again.'));
  expect(screen.getByRole('alert').textContent).not.toBe('Session expired. Sign in again.');
});

it('keeps the switch after a signed-in reader without Arabic in the browser returns to English', async () => {
  const { offersLanguage, setLanguage } = await import('../src/i18n');
  vi.spyOn(navigator, 'languages', 'get').mockReturnValue(['en-US']);
  setLanguage('ar');
  setLanguage('en');
  expect(offersLanguage(true)).toBe(true);
});

it('marks the Arabic loading text as Arabic inside a screen that stays English', async () => {
  const { setLanguage } = await import('../src/i18n');
  const { Feedback } = await import('../src/ui');
  const { Untranslated } = await import('../src/untranslated');
  render(<Untranslated><Feedback pending/></Untranslated>);
  const status = screen.getByRole('status');
  expect([status.getAttribute('lang'), status.getAttribute('dir')]).toEqual([null, null]);
  act(() => setLanguage('ar'));
  const loading = screen.getByRole('status');
  expect([loading.getAttribute('lang'), loading.getAttribute('dir')]).toEqual(['ar', 'rtl']);
});

it('names the directory time clearly', async () => {
  const { arabic } = await import('../src/i18n-ar');
  expect(arabic['Directory as of']).toBe('بيانات الدليل حتى');
});
