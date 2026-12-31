import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { EngineeringIntent } from '../src/pages/engineering-intent';
import { createScope, DataScope } from '../src/session';

const workspace = '00000000-0000-0000-0000-000000000001';
const principal = '00000000-0000-0000-0000-000000000002';
const project = '00000000-0000-0000-0000-000000000003';
const profile = '00000000-0000-0000-0000-000000000004';
const task = '00000000-0000-0000-0000-000000000005';
const base = '/api/v1/workspaces/' + workspace;
const tooLong = 'This issue’s text is over the 8,192-byte build limit. Shorten or split the issue, sync it, then request the build again.';
const stale = 'Stale revision or conflicting state. Refresh and review the current record.';
const retryHint = 'Retry the same request to recover its receipt.';

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

async function requestBuild(headers: Record<string, string>) {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const { pathname } = new URL(String(input));
    if (pathname === base + '/projects')
      return Response.json({ projects: [{ id: project, workspace, owner: principal, visibility: 'personal', name: 'Project' }], after: null });
    if (pathname === base + '/projects/' + project + '/profiles')
      return Response.json({ profiles: [{ id: profile, name: 'Profile', revision: 7, sourceKind: 'remote-git' }], after: null });
    expect([init?.method, pathname]).toEqual(['POST', base + '/engineering/intents']);
    return Response.json({ reason: 'InputLimitExceeded' }, { status: 409, headers });
  });
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><EngineeringIntent principal={principal} imported={{ task, revision: 'fixture-revision' }}/></DataScope>);
  fireEvent.click(await screen.findByRole('button', { name: 'Project intent for this task' }));
  await screen.findByRole('option', { name: /Project ·/ });
  fireEvent.change(screen.getByLabelText('Project', { exact: true }), { target: { value: project } });
  await screen.findByRole('option', { name: /Profile · remote Git · revision 7/ });
  fireEvent.change(screen.getByLabelText('Code profile revision'), { target: { value: profile + ':7' } });
  fireEvent.change(screen.getByLabelText('Intent mode'), { target: { value: 'Build' } });
  const label = 'Record provisional intent';
  fireEvent.click(screen.getByRole('button', { name: label }));
  fireEvent.click(within(screen.getByRole('dialog', { name: label })).getByRole('button', { name: 'Confirm' }));
}

it('explains that the issue text is too long and does not suggest a retry', async () => {
  await requestBuild({ 'X-Confluxor-Engineering': 'issue-text-too-long' });
  await screen.findByText(tooLong);
  expect(screen.queryByText(retryHint)).toBeNull();
});

it('keeps the general message and retry hint for any other conflict', async () => {
  await requestBuild({});
  await screen.findByText(stale);
  expect(screen.getByText(retryHint)).toBeTruthy();
  expect(screen.queryByText(tooLong)).toBeNull();
});
