import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { installationGrants } from '../src/pages/installation';
import { TeamWorkspaceCreation, teamWorkspaceGrant, teamWorkspaceReceipt } from '../src/pages/team-workspace-creation';

const principal = '00000000-0000-0000-0000-000000000001';
const operation = '00000000-0000-0000-0000-000000000002';
const workspace = '00000000-0000-0000-0000-000000000003';
const revision = 'b'.repeat(64);

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('accepts the explicit team creation grant for the signed-in human only', () => {
  const capability = { principal, identityKind: 'user', authorizationVersion: 1, workspace: null,
    installationGrants: [{ operation: teamWorkspaceGrant, scope: 'installation', revision }] };
  expect(installationGrants(capability, principal).has(teamWorkspaceGrant)).toBe(true);
  expect(installationGrants({ ...capability, installationGrants: [] }, principal).has(teamWorkspaceGrant)).toBe(false);
  expect(() => installationGrants(capability, workspace)).toThrow();
});

it('validates the exact operation and refuses extra response data', () => {
  expect(teamWorkspaceReceipt({ operation, workspace, revision: 1 }, operation)).toEqual({ workspace, revision: 1 });
  expect(() => teamWorkspaceReceipt({ operation: workspace, workspace, revision: 1 }, operation)).toThrow();
  expect(() => teamWorkspaceReceipt({ operation, workspace, revision: 1, name: 'untrusted' }, operation)).toThrow();
});

it('retries the same normalized, exactly bound request after an unavailable result', async () => {
  const writes: unknown[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, options) => {
    expect(new URL(String(input), 'https://console.test/').pathname).toBe('/api/v1/platform/workspaces/changes');
    expect(options?.method).toBe('POST');
    const body = JSON.parse(String(options?.body));
    writes.push(body);
    return writes.length === 1 ? new Response(null, { status: 503 }) :
      new Response(JSON.stringify({ operation: body.operation, workspace, revision: 1 }), { status: 200 });
  });
  openPanel(new AbortController().signal);
  fireEvent.change(screen.getByLabelText('Workspace name'), { target: { value: ' R&D ' } });
  fireEvent.click(screen.getByRole('button', { name: 'Create workspace' }));
  await screen.findByRole('alert');
  fireEvent.click(screen.getByRole('button', { name: 'Retry creation' }));
  await screen.findByText(workspace);
  await waitFor(() => expect(writes).toHaveLength(2));
  expect(writes[0]).toEqual({
    version: 1, operation: expect.any(String), action: 'create', expectedRevision: 0,
    expectedGrantRevision: revision, displayName: 'R&D',
  });
  expect(writes[1]).toEqual(writes[0]);
});


function openPanel(lifetime: AbortSignal, actor = principal, grantRevision = revision) {
  const boundary = createScope('synthetic', '', vi.fn(), lifetime);
  const panel = render(<DataScope scope={boundary.scope}>
    <TeamWorkspaceCreation lifetime={lifetime} principal={actor} grantRevision={grantRevision}/>
  </DataScope>);
  return () => { panel.unmount(); boundary.dispose(); };
}

it('reconciles a lost response after revalidation reproduces the panel and limits cached intent to the exact session authority', async () => {
  const writes: unknown[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_input, options) => {
    const body = JSON.parse(String(options?.body));
    writes.push(body);
    if (writes.length === 1) return new Promise((_resolve, reject) => {
      options?.signal?.addEventListener('abort', () => reject(options.signal?.reason), { once: true });
    });
    return new Response(JSON.stringify({ operation: body.operation, workspace, revision: 1 }), { status: 200 });
  });
  const life = new AbortController();
  const initial = openPanel(life.signal);
  fireEvent.change(screen.getByLabelText('Workspace name'), { target: { value: 'Unconfirmed team' } });
  fireEvent.click(screen.getByRole('button', { name: 'Create workspace' }));
  await waitFor(() => expect(writes).toHaveLength(1));
  initial();

  for (const [actor, grant, lifetime] of [
    [workspace, revision, life.signal], [principal, 'c'.repeat(64), life.signal],
    [principal, revision, new AbortController().signal],
  ] as const) {
    const other = openPanel(lifetime, actor, grant);
    expect(screen.queryByRole('button', { name: 'Retry creation' })).toBeNull();
    expect((screen.getByLabelText('Workspace name') as HTMLInputElement).value).toBe('');
    other();
  }

  const revalidated = openPanel(life.signal);
  expect((screen.getByLabelText('Workspace name') as HTMLInputElement).value).toBe('Unconfirmed team');
  fireEvent.click(screen.getByRole('button', { name: 'Retry creation' }));
  await screen.findByText(workspace);
  expect(writes).toHaveLength(2);
  expect(writes[1]).toEqual(writes[0]);
  revalidated();
  life.abort();
});
