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
  const boundary = createScope('synthetic', '', vi.fn(), new AbortController().signal);
  render(<DataScope scope={boundary.scope}><TeamWorkspaceCreation grantRevision={revision}/></DataScope>);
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
