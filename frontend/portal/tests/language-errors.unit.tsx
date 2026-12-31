// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://console.test/"}
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';

beforeEach(() => { vi.resetModules(); localStorage.clear(); history.replaceState(null, '', '/console/user'); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

it('marks an English sign-in error as English, left to right, on the Arabic page', async () => {
  localStorage.setItem('confluxor.language', 'ar');
  vi.spyOn(window, 'open').mockReturnValue(null);
  const { App } = await import('../src/app');
  await act(async () => { render(<App/>); });
  await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'تسجيل الدخول' })); });
  const alert = screen.getByRole('alert');
  expect(alert.textContent).toBe('Allow the sign-in popup and try again.');
  expect([alert.getAttribute('lang'), alert.getAttribute('dir')]).toEqual(['en', 'ltr']);
});

it('leaves a translated error in the page language and direction', async () => {
  const { Feedback } = await import('../src/ui');
  render(<Feedback error={new Error('تعذّر التحقق.')}/>);
  const alert = screen.getByRole('alert');
  expect([alert.getAttribute('lang'), alert.getAttribute('dir')]).toEqual([null, null]);
});
