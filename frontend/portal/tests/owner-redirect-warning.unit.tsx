import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { ownerRegistrationAvailable, signIn } from '../src/auth';
import { ExceptionHistory } from '../src/pages/exception-history';
import { PersonalSetup } from '../src/pages/personal-setup';
import { DataScope, createScope } from '../src/session';

vi.mock('../src/auth', () => ({ ownerRegistrationAvailable: vi.fn(), signIn: vi.fn() }));
const [owner, workspace, grant] = [1, 2, 3].map(i => '10000000-0000-0000-0000-' + String(i).padStart(12, '0')) as [string, string, string];
const warning = /ends your current session.*sign in again/;

beforeEach(() => { vi.mocked(signIn).mockResolvedValue(null); });
afterEach(() => { cleanup(); vi.resetAllMocks(); });

function show(page: 'setup' | 'history', resumed = false) {
  const life = new AbortController();
  const { scope } = createScope('', workspace, () => undefined, life.signal);
  render(page === 'setup' ? <PersonalSetup principal={owner} lifetime={life.signal} open={vi.fn()}
    resume={resumed ? { purpose: 'bootstrap', principal: owner, create: false } : undefined}/> :
    <DataScope scope={scope}><ExceptionHistory workspace={workspace}
      resume={resumed ? { purpose: 'exception', workspace, grant } : undefined}/></DataScope>);
  return screen.findByRole('button', { name: page === 'setup' ? 'Verify owner and check setup' : 'Verify owner and view history' });
}

it.each(['setup', 'history'] as const)('warns on the %s page before a redirect ends the session', async page => {
  vi.mocked(ownerRegistrationAvailable).mockResolvedValue(false);
  await show(page);
  expect(screen.getByText(warning)).toBeTruthy();
  expect(signIn).not.toHaveBeenCalled();
});
it.each(['setup', 'history'] as const)('does not warn on the %s page when native verification keeps the session', async page => {
  vi.mocked(ownerRegistrationAvailable).mockResolvedValue(true);
  await show(page);
  expect(screen.queryByText(warning)).toBeNull();
});
it.each(['setup', 'history'] as const)('does not warn on the %s page after the redirect already ended the session', async page => {
  await show(page, true);
  expect(screen.queryByText(warning)).toBeNull();
});
