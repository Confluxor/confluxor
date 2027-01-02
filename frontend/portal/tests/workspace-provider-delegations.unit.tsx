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

const initial = { workspace, principal: target, revision: 0, state: 'unassigned', grantRevision: revision, expiresAtUtc: null };
const laterExpiry = '2031-10-21T13:40:00Z';

function json(data: unknown, status = 200) { return new Response(JSON.stringify(data), { status }); }
function viewButton() { return screen.getByRole('button', { name: 'Read member delegation' }); }
function grantButton() { return screen.getByRole('button', { name: 'Grant provider read' }); }
function updateExpiry(value: string) { fireEvent.change(screen.getByLabelText('Optional expiry in UTC'), { target: { value } }); }
function setTarget(value: string) { fireEvent.change(screen.getByLabelText('Member principal UUID'), { target: { value } }); }
function mountSession(lifetime: AbortSignal, principal = actor, space = workspace) {
  const boundary = createScope('fixture', space, vi.fn(), lifetime);
  const panel = render(<DataScope scope={boundary.scope}>
    <WorkspaceProviderDelegations workspace={space} lifetime={lifetime} actor={principal} administrator/>
  </DataScope>);
  return () => { panel.unmount(); boundary.dispose(); };
}
function body(options?: RequestInit) { return JSON.parse(String(options?.body)); }
function receipt(command: { resource: string; principal: string; operation: string; expectedRevision: number }, extra = {}) {
  return { workspace: command.resource, principal: command.principal, operation: command.operation, revision: command.expectedRevision + 1, ...extra };
}

it.each([
  { workspace: target }, { principal: actor }, { revision: -1 }, { grantRevision: 'A'.repeat(64) },
  { grantRevision: 'x' }, { state: 'queued' }, { state: 'active' }, { revision: 1 },
  { expiresAtUtc: laterExpiry }, { revision: 1, state: 'active', expiresAtUtc: 13 },
  { revision: 1, state: 'active', expiresAtUtc: 'never' },
])('rejects an inconsistent exact-member authority datum %#', patch => {
  expect(() => decodeProviderDelegation({ ...initial, ...patch }, workspace, target)).toThrow();
});

it.each([
  { workspace: target }, { policyRevision: -1 }, { effectiveProviderRefs: null },
  { effectiveProviderRefs: Array.from({ length: 65 }, (_, index) => 'p' + index) },
  { effectiveProviderRefs: [4] }, { effectiveProviderRefs: ['/unsafe'] },
  { effectiveProviderRefs: ['p','p'] }, { actor },
])('rejects an inconsistent minimal provider response %#', patch => {
  expect(() => decodeDelegatedProviderEligibility({ workspace, policyRevision: 1, effectiveProviderRefs: ['stock-b'], ...patch }, workspace)).toThrow();
});

it('revalidates on refresh and removes previous provider names when the read is denied', async () => {
  let calls = 0;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async () => {
    calls++;
    if (calls === 1) return json({ workspace, policyRevision: 1, effectiveProviderRefs: ['stock-b'] });
    if (calls === 2) return json({ workspace, policyRevision: 2, effectiveProviderRefs: [] });
    return json({}, 404);
  });
  show(false);
  fireEvent.click(screen.getByRole('button', { name: 'View delegated providers' }));
  await screen.findByText('stock-b');
  fireEvent.click(screen.getByRole('button', { name: 'Refresh delegated providers' }));
  await screen.findByText('No effective provider references.');
  fireEvent.click(screen.getByRole('button', { name: 'Refresh delegated providers' }));
  await screen.findByRole('alert');
  expect(screen.queryByText('stock-b')).toBeNull();
  expect(screen.queryByText('No effective provider references.')).toBeNull();
});

it.each([400,409,422])('requires a fresh recorded state before correcting %i, including after remount', async status => {
  const life = new AbortController();
  const writes: ReturnType<typeof body>[] = [];
  let denyRefresh = false;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_input, options) => {
    if (options?.method === 'POST') {
      const command = body(options);
      writes.push(command);
      return writes.length === 1 ? json({}, status) : json(receipt(command), 201);
    }
    if (denyRefresh) return json({}, 503);
    return json(writes.length && status === 409 ?
      { ...initial, state: 'active', revision: 2, expiresAtUtc: laterExpiry } : initial);
  });
  const first = mountSession(life.signal);
  setTarget(actor);
  expect((viewButton() as HTMLButtonElement).disabled).toBe(true);
  setTarget(target);
  fireEvent.click(viewButton());
  await screen.findByRole('button', { name: 'Grant provider read' });
  updateExpiry('2031-19-21T13:40:00Z');
  expect((grantButton() as HTMLButtonElement).disabled).toBe(true);
  updateExpiry(status === 400 ? '2031-02-31T13:40:00Z' : laterExpiry);
  fireEvent.click(grantButton());
  const refreshLabel = 'Refresh recorded delegation and edit';
  await screen.findByRole('button', { name: refreshLabel });
  expect(screen.queryByRole('button', { name: 'Retry delegation command' })).toBeNull();
  first();

  const second = mountSession(life.signal);
  await screen.findByText(status === 409 ? 'active at revision 2 through ' + laterExpiry : 'unassigned at revision 0');
  expect(screen.queryByLabelText('Optional expiry in UTC')).toBeNull();
  denyRefresh = true;
  fireEvent.click(screen.getByRole('button', { name: refreshLabel }));
  await screen.findByRole('alert');
  expect(screen.queryByLabelText('Optional expiry in UTC')).toBeNull();
  expect(writes).toHaveLength(1);

  denyRefresh = false;
  // The alert can show while the failed refresh is still finishing, with the button disabled.
  await waitFor(() => expect((screen.getByRole('button', { name: refreshLabel }) as HTMLButtonElement).disabled).toBe(false));
  fireEvent.click(screen.getByRole('button', { name: refreshLabel }));
  await screen.findByLabelText('Optional expiry in UTC');
  updateExpiry('2031-10-21T12:40:00Z');
  fireEvent.click(grantButton());
  await screen.findByText(`Delegation recorded at revision ${status === 409 ? 3 : 1}.`);
  expect(writes[1]).toMatchObject({ expectedRevision: status === 409 ? 2 : 0, expiresAtUtc: '2031-10-21T12:40:00Z' });
  expect(writes[1].operation).not.toBe(writes[0].operation);
  fireEvent.click(screen.getByRole('button', { name: 'Review another change' }));
  await screen.findByLabelText('Optional expiry in UTC');
  second();
  life.abort();
});

it('keeps an ambiguous command across authority refresh, isolates session subjects and uses the exact original withdrawal', async () => {
  const life = new AbortController();
  const written: ReturnType<typeof body>[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_input, options) => {
    if (options?.method === 'POST') {
      const command = body(options);
      written.push(command);
      return written.length === 1 ? new Promise((_resolve, reject) => {
        options.signal?.addEventListener('abort', () => reject(options.signal?.reason), { once: true });
      }) : json(receipt(command), 200);
    }
    return json({ ...initial, state: 'active', revision: 6 });
  });
  const first = mountSession(life.signal);
  setTarget(target);
  fireEvent.click(viewButton());
  fireEvent.click(await screen.findByRole('button', { name: 'Withdraw provider read' }));
  await waitFor(() => expect(written).toHaveLength(1));
  first();

  for (const [currentLife, currentActor, currentWorkspace] of [
    [life.signal, target, workspace], [life.signal, actor, target], [new AbortController().signal, actor, workspace],
  ] as const) {
    const different = mountSession(currentLife, currentActor, currentWorkspace);
    expect((screen.getByLabelText('Member principal UUID') as HTMLInputElement).value).toBe('');
    expect(screen.queryByRole('button', { name: 'Retry delegation command' })).toBeNull();
    different();
  }

  const restored = mountSession(life.signal);
  fireEvent.click(await screen.findByRole('button', { name: 'Retry delegation command' }));
  await screen.findByText('Delegation recorded at revision 7.');
  expect(written[1]).toEqual(written[0]);
  expect(written[1]).toMatchObject({ state: 'withdrawn', expectedRevision: 6 });
  expect(written[1]).not.toHaveProperty('expiresAtUtc');
  restored();
  life.abort();
});

it('blocks replay under a changed activation until it has refreshed the exact target and permits a fresh command', async () => {
  const life = new AbortController();
  const commands: ReturnType<typeof body>[] = [];
  let grant = revision;
  let reads = 0;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_input, options) => {
    if (options?.method === 'POST') {
      const command = body(options);
      commands.push(command);
      return commands.length === 1 ? json({}, 503) : json(receipt(command), 201);
    }
    reads++;
    return json({ ...initial, grantRevision: grant });
  });
  const first = mountSession(life.signal);
  setTarget(target);
  fireEvent.click(viewButton());
  await screen.findByRole('button', { name: 'Grant provider read' });
  fireEvent.click(viewButton());
  await waitFor(() => expect(reads).toBeGreaterThanOrEqual(2));
  fireEvent.click(grantButton());
  await screen.findByRole('alert');
  first();

  grant = 'c'.repeat(64);
  const second = mountSession(life.signal);
  const refresh = await screen.findByRole('button', { name: 'Refresh recorded delegation and edit' });
  expect(screen.queryByRole('button', { name: 'Retry delegation command' })).toBeNull();
  fireEvent.click(refresh);
  fireEvent.click(await screen.findByRole('button', { name: 'Grant provider read' }));
  await screen.findByText('Delegation recorded at revision 1.');
  expect(commands[1].expectedGrantRevision).toBe(grant);
  expect(commands[1].operation).not.toBe(commands[0].operation);
  second();
  life.abort();
});

it.each([{ workspace: target }, { principal: actor }, { operation: actor }, { revision: 99 }])(
  'does not resolve a command from an unrelated receipt %#', async patch => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(async (_input, options) => {
      if (options?.method === 'POST') return json(receipt(body(options), patch), 201);
      return json(initial);
    });
    show(true);
    setTarget(target);
    fireEvent.click(viewButton());
    fireEvent.click(await screen.findByRole('button', { name: 'Grant provider read' }));
    await screen.findByRole('alert');
    expect(screen.getByRole('button', { name: 'Retry delegation command' })).toBeTruthy();
    expect(screen.queryByText('Delegation recorded at revision 1.')).toBeNull();
  },
);

it('keeps an inaccessible member’s original command isolated while another target proceeds', async () => {
  const life = new AbortController();
  const alternative = '00000000-0000-0000-0000-000000000004';
  const changedRevision = 'b'.repeat(64);
  const written: ReturnType<typeof body>[] = [];
  let disappeared = false;
  let grantRevision = revision;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, options) => {
    if (options?.method === 'POST') {
      const command = body(options);
      written.push(command);
      if (written.length === 1) {
        disappeared = true;
        return json({}, 422);
      }
      return json(receipt(command), 201);
    }
    const selected = String(input).split('/').at(-1);
    if (selected === target && disappeared) return json({}, 404);
    return json({ ...initial, principal: selected, grantRevision });
  });

  const first = mountSession(life.signal);
  setTarget(target);
  fireEvent.click(viewButton());
  fireEvent.click(await screen.findByRole('button', { name: 'Grant provider read' }));
  const refreshLabel = 'Refresh recorded delegation and edit';
  fireEvent.click(await screen.findByRole('button', { name: refreshLabel }));
  await screen.findByRole('alert');
  expect(screen.queryByLabelText('Optional expiry in UTC')).toBeNull();

  setTarget(alternative);
  fireEvent.click(viewButton());
  fireEvent.click(await screen.findByRole('button', { name: 'Grant provider read' }));
  await screen.findByText('Delegation recorded at revision 1.');
  expect(written[1].principal).toBe(alternative);
  expect(written[1].operation).not.toBe(written[0].operation);
  first();

  const second = mountSession(life.signal);
  expect((screen.getByLabelText('Member principal UUID') as HTMLInputElement).value).toBe(alternative);
  disappeared = false;
  grantRevision = changedRevision;
  setTarget(target);
  fireEvent.click(viewButton());
  expect(screen.queryByRole('button', { name: 'Retry delegation command' })).toBeNull();
  await screen.findByText('unassigned at revision 0');
  expect(screen.queryByRole('button', { name: 'Grant provider read' })).toBeNull();
  fireEvent.click(await screen.findByRole('button', { name: refreshLabel }));
  fireEvent.click(await screen.findByRole('button', { name: 'Grant provider read' }));
  await screen.findByText('Delegation recorded at revision 1.');
  expect(written[2]).toMatchObject({ principal: target, expectedGrantRevision: changedRevision });
  expect(written[2].operation).not.toBe(written[0].operation);
  second();
  life.abort();
});

it('does not discard an ambiguous 404 and reselects its exact original recipient for replay', async () => {
  const life = new AbortController();
  const alternative = '00000000-0000-0000-0000-000000000004';
  const commands: ReturnType<typeof body>[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, options) => {
    if (options?.method === 'POST') {
      const command = body(options);
      commands.push(command);
      return commands.length === 1 ? json({}, 404) : json(receipt(command), 200);
    }
    return json({ ...initial, principal: String(input).split('/').at(-1) });
  });

  const close = mountSession(life.signal);
  setTarget(target);
  fireEvent.click(viewButton());
  fireEvent.click(await screen.findByRole('button', { name: 'Grant provider read' }));
  await screen.findByRole('alert');
  setTarget(alternative);
  fireEvent.click(viewButton());
  await screen.findByRole('button', { name: 'Grant provider read' });
  expect(commands).toHaveLength(1);
  setTarget(target);
  fireEvent.click(viewButton());
  fireEvent.click(await screen.findByRole('button', { name: 'Retry delegation command' }));
  await screen.findByText('Delegation recorded at revision 1.');
  expect(commands[1]).toEqual(commands[0]);
  close();
  life.abort();
});
