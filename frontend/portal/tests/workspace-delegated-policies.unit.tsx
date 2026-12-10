import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { WorkspaceDelegatedPolicies } from '../src/pages/workspace-delegated-policies';

const workspace = '00000000-0000-4000-8000-000000000001';
const rule = '00000000-0000-4000-8000-000000000002';
const recipient = '00000000-0000-4000-8000-000000000003';
const ref = 'a'.repeat(64), policyDigest = 'b'.repeat(64), grant = 'c'.repeat(64);
const timestamp = '2030-01-01T00:00:00Z';
const answer = (data: unknown, status = 200) => new Response(JSON.stringify(data), { status });
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

// jsdom models the open attribute without implementing these native methods.
HTMLDialogElement.prototype.showModal ??= function () { this.open = true; };
HTMLDialogElement.prototype.close ??= function () { this.open = false; };

function show(administrator: boolean) {
  const boundary = createScope('fixture', workspace, vi.fn(), new AbortController().signal);
  render(<DataScope scope={boundary.scope}><WorkspaceDelegatedPolicies workspace={workspace} administrator={administrator}/></DataScope>);
}

it('submits exact model and funding restrictions with the bounded fallback setting', async () => {
  const calls: unknown[] = [];
  const page = { version: 2, workspace, revision: 0, operation: null, installationRevision: grant,
    allowedProviderRefs: null, eligibleProviderRefs: ['approved'],
    eligibleModels: [{ provider: 'approved', model: 'qualified', revision: 'v1', reference: ref }], routingLimit: null };
  let saved: object | undefined;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_url, init) => {
    if (init?.method !== 'POST') return answer(saved ?? page);
    const body = JSON.parse(String(init.body));
    calls.push(body);
    saved = { ...page, operation: body.operation, revision: 1, allowedProviderRefs: body.allowedProviderRefs, routingLimit: body.routingLimit };
    return answer(saved);
  });
  show(true);
  fireEvent.click(screen.getByRole('button', { name: 'Load routing policy' }));
  await screen.findByText('approved · qualified · v1');
  fireEvent.click(screen.getByLabelText('Disallow fallback dispatch'));
  fireEvent.click(screen.getByLabelText('MeteredMonetary'));
  fireEvent.click(screen.getByRole('button', { name: 'Save routing restriction' }));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  await waitFor(() => expect(calls).toEqual([expect.objectContaining({ expectedRevision: 0, expectedInstallationRevision: grant,
    allowedProviderRefs: ['approved'], routingLimit: { modelRevisionRefs: [ref], maximumFallbacks: 0,
      fundingClasses: ['Local', 'PrepaidMonetaryCredit', 'Subscription'] } })]));
  await screen.findByText('Policy revision 1.');
});

it('confirms a delegation only for the exact current rule, principal and activation', async () => {
  const calls: unknown[] = [];
  const initial = { workspace, principal: recipient, rule, revision: 0, policyVersion: 2, policyDigest, grantRevision: grant,
    state: 'unassigned', expiresAtUtc: null, operation: null };
  let latest: object = initial;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_url, init) => {
    if (init?.method !== 'POST') return answer(latest);
    const body = JSON.parse(String(init.body));
    calls.push(body);
    latest = { ...initial, operation: body.operation, revision: 1, state: body.state, expiresAtUtc: timestamp.replace('Z', '+00:00') };
    return answer(latest, 201);
  });
  show(true);
  fireEvent.change(screen.getByLabelText('Recipient principal ID'), { target: { value: recipient } });
  fireEvent.change(screen.getByLabelText('Rule ID', { exact: true }), { target: { value: rule } });
  fireEvent.click(screen.getByRole('button', { name: 'Load governance delegation' }));
  await screen.findByText('unassigned');
  fireEvent.change(screen.getByLabelText('Expires at (UTC)'), { target: { value: timestamp } });
  fireEvent.click(screen.getByRole('button', { name: 'Grant governance evidence read' }));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  await waitFor(() => expect(calls).toEqual([expect.objectContaining({ expectedRevision: 0, expectedGrantRevision: grant,
    policyVersion: 2, policyDigest, state: 'active', expiresAtUtc: timestamp })]));
  await screen.findByRole('button', { name: 'Withdraw governance evidence read' });
});

it('clears the delegated evidence when the target changes and rejects a mismatched response', async () => {
  const response = { workspace, rule, policyVersion: 2, policyDigest, delegationRevision: 1,
    rows: [{ revision: 1, transition: 'Opened', severity: 2, recordedAtUtc: timestamp }] };
  vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(answer(response)).mockResolvedValueOnce(answer({ ...response, rule: recipient }));
  show(false);
  expect(screen.queryByRole('button', { name: 'Load governance delegation' })).toBeNull();
  fireEvent.change(screen.getByLabelText('Governance rule ID'), { target: { value: rule } });
  fireEvent.change(screen.getByLabelText('Policy version'), { target: { value: '2' } });
  fireEvent.click(screen.getByRole('button', { name: 'Read delegated evidence' }));
  await screen.findByText('Opened');
  fireEvent.change(screen.getByLabelText('Policy version'), { target: { value: '3' } });
  expect(screen.queryByText('Opened')).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'Read delegated evidence' }));
  await screen.findByRole('alert');
  expect(screen.queryByText('Opened')).toBeNull();
});

it('retries a withdrawal with the same operation when the returned grant revision is stale', async () => {
  const initial = { workspace, principal: recipient, rule, revision: 7, policyVersion: 2, policyDigest,
    grantRevision: grant, state: 'active', expiresAtUtc: timestamp, operation: null };
  const commands: { operation: string; state: string; expectedRevision: number; expiresAtUtc: string | null }[] = [];
  let committed: object = initial;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_url, init) => {
    if (init?.method !== 'POST') return answer(committed);
    const command = JSON.parse(String(init.body));
    commands.push(command);
    committed = { ...initial, operation: command.operation, revision: 8, state: 'withdrawn', expiresAtUtc: null };
    return answer(commands.length === 1 ? { ...committed, grantRevision: 'd'.repeat(64) } : committed);
  });
  show(true);
  fireEvent.change(screen.getByLabelText('Recipient principal ID'), { target: { value: recipient } });
  fireEvent.change(screen.getByLabelText('Rule ID', { exact: true }), { target: { value: rule } });
  fireEvent.click(screen.getByRole('button', { name: 'Load governance delegation' }));
  async function withdraw() {
    fireEvent.click(await screen.findByRole('button', { name: 'Withdraw governance evidence read' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  }
  await withdraw();
  await screen.findByRole('alert');
  expect(screen.queryByText('withdrawn')).toBeNull();
  await withdraw();
  await screen.findByText('withdrawn');
  expect(commands).toHaveLength(2);
  expect(commands[0]).toMatchObject({ state: 'withdrawn', expectedRevision: 7, expectedGrantRevision: grant,
    policyDigest, policyVersion: 2, expiresAtUtc: null });
  expect(commands[1]).toEqual(commands[0]);
  expect(screen.queryByRole('button', { name: 'Withdraw governance evidence read' })).toBeNull();
});
