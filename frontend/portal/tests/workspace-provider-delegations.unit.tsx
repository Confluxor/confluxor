import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import WorkspaceProviderDelegations, { decodeDelegatedProviderEligibility, decodeProviderDelegation } from '../src/pages/workspace-provider-delegations';

const workspace = '00000000-0000-0000-0000-000000000001';
const actor = '00000000-0000-0000-0000-000000000002';
const target = '00000000-0000-0000-0000-000000000003';
const revision = 'a'.repeat(64);
const route = '/api/v1/workspaces/' + workspace + '/delegations';

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function show(administrator: boolean) {
  const lifetime = new AbortController().signal;
  const boundary = createScope('fixture', workspace, vi.fn(), lifetime);
  render(<DataScope scope={boundary.scope}>
    <WorkspaceProviderDelegations workspace={workspace} lifetime={lifetime} actor={actor} administrator={administrator}/>
  </DataScope>);
}

it('rejects unrelated or extra provider eligibility projections', () => {
  expect(decodeDelegatedProviderEligibility({ workspace, policyRevision: 1, effectiveProviderRefs: ['stock-b'] }, workspace))
    .toEqual({ revision: 1, providers: ['stock-b'] });
  expect(() => decodeDelegatedProviderEligibility({ workspace: target, policyRevision: 1, effectiveProviderRefs: ['stock-b'] }, workspace)).toThrow();
  expect(() => decodeDelegatedProviderEligibility({ workspace, policyRevision: 1, effectiveProviderRefs: ['stock-b'], billing: {} }, workspace)).toThrow();
  expect(() => decodeProviderDelegation({ workspace, principal: actor, revision: 0, state: 'unassigned',
    grantRevision: revision, expiresAtUtc: null }, workspace, target)).toThrow();
});

it('shows effective refs only after a delegated read and hides the management control for a member', async () => {
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    expect(String(input)).toContain(route + '/provider-eligibility');
    return new Response(JSON.stringify({ workspace, policyRevision: 1, effectiveProviderRefs: ['stock-b'] }));
  });
  show(false);
  expect(fetch).not.toHaveBeenCalled();
  expect(screen.queryByRole('button', { name: 'Read member delegation' })).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'View delegated providers' }));
  await screen.findByText('stock-b');
});

it('submits only the chosen principal, workspace, narrow action and exact CAS revision', async () => {
  const writes: unknown[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, request) => {
    if (request?.method === 'POST') {
      expect(String(input)).toContain(route + '/changes');
      const command = JSON.parse(String(request.body));
      writes.push(command);
      return new Response(JSON.stringify({ workspace, principal: target, operation: command.operation, revision: 1 }), { status: 201 });
    }
    expect(String(input)).toContain(route + '/' + target);
    return new Response(JSON.stringify({ workspace, principal: target, revision: 0,
      state: 'unassigned', grantRevision: revision, expiresAtUtc: null }));
  });
  show(true);
  fireEvent.change(screen.getByLabelText('Member principal UUID'), { target: { value: target } });
  fireEvent.click(screen.getByRole('button', { name: 'Read member delegation' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Grant provider read' }));
  await screen.findByText('Delegation recorded at revision 1.');
  await waitFor(() => expect(writes).toEqual([{ version: 1, operation: expect.any(String), principal: target,
    resource: workspace, operations: ['workspace.providers.read'], expectedRevision: 0,
    expectedGrantRevision: revision, state: 'active' }]));
});
