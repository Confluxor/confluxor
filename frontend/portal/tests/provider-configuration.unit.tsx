import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { installationGrants } from '../src/pages/installation';
import { providerConfiguration, ProviderConfiguration, providerConfigurationGrant } from '../src/pages/provider-configuration';
import { createScope, DataScope } from '../src/session';

const actor = '10000000-0000-4000-8000-000000000001';
const base = '20000000-0000-4000-8000-000000000001';
const alternate = '30000000-0000-4000-8000-000000000001';
const inventory = 'a'.repeat(64);
const initialRevision = 'b'.repeat(64);
const newRevision = 'c'.repeat(64);
const seal = 'd'.repeat(64);
const grants = new Set(['stage', 'activate', 'rollback'].map(action => 'installation.engineering.' + action));
const names = ['installation.providers.read', 'installation.engineering.read', providerConfigurationGrant];
const disabled = { provider: 'old-provider', model: null, modelRevision: null, enabled: false,
  funding: 'Subscription', location: 'OutsideDeployment', adapter: null, credentialMechanism: null, evidenceRevision: null,
  qualifiedAtUtc: null, statusExpiresAtUtc: null, inputTokens: null, outputTokens: null, qualification: 'disabled', executionMode: null, enrolledRoles: [] };
const qualified = { provider: 'verified-provider', model: 'exact-model', modelRevision: 'exact-model-v2', enabled: true,
  funding: 'Local', location: 'InsideDeployment', adapter: 'qualified-gateway', credentialMechanism: 'gateway-bearer',
  evidenceRevision: 'e'.repeat(64), qualifiedAtUtc: '2026-12-09T10:00:00Z', statusExpiresAtUtc: '2026-12-09T10:10:00Z',
  inputTokens: 16384, outputTokens: 258, qualification: 'retained-qualified', executionMode: 'PureInference', enrolledRoles: ['Author'] };
const initial = { generation: base, revision: initialRevision, profile: 'subscription-first', routing: 'deployment-default',
  roles: [], hasEnrolledFallback: false, providers: [disabled] };
const candidate = { generation: alternate, revision: newRevision, profile: 'qualified-inference', routing: 'Provider', roles: ['Author'],
  hasEnrolledFallback: true, providers: [qualified] };

const page = { version: 1, owner: 'managed', expectedVersion: 0, inventory, defaultGeneration: base, runningGeneration: base,
  loadedVersion: 0, selected: null, latest: null, rollbackTargets: [], dispatchEnabled: false, generations: [initial, candidate], stoppedProviders: [] };
const stage = { version: 1, generation: alternate, inventory, action: 'stage' };
const activation = { version: 2, generation: alternate, inventory, action: 'activate' };
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });

function show(permissions = grants) {
  const { scope } = createScope('fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><ProviderConfiguration actor={actor} grants={permissions}/></DataScope>);
}
function confirm(label: string) {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  fireEvent.click(screen.getByRole('button', { name: label }));
  const dialog = screen.getByRole('dialog');
  fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm' }));
}
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('binds the portal affordance to independent provider and engineering read grants', () => {
  const session = (selection: string[], last = inventory) => ({ principal: actor, identityKind: 'user', workspace: null, authorizationVersion: 1,
    installationGrants: selection.map(operation => ({ operation, scope: 'installation',
      revision: operation === providerConfigurationGrant ? last : inventory })) });
  expect(installationGrants(session(names), actor).has(providerConfigurationGrant)).toBe(true);
  expect(installationGrants(session(names.slice(1)), actor).has(providerConfigurationGrant)).toBe(false);
  expect(installationGrants(session(names, seal), actor).has(providerConfigurationGrant)).toBe(false);
});

it('rejects unsupported provider profiles, evidence and selection states', () => {
  expect(providerConfiguration({ ...page, owner: 'deployment', inventory: null })).toEqual({ owner: 'deployment' });
  expect(providerConfiguration({ ...page, generations: [initial, { ...candidate,
    providers: [{ ...qualified, provider: null, credential: 'private' }] }] })).toMatchObject({
    profiles: [initial, { ...candidate, providers: [{ ...qualified, provider: 'Withheld' }] }],
  });
  const bad = [
    { version: 2 }, { owner: 'other' }, { runningGeneration: actor }, { runningGeneration: 'bad' },
    { defaultGeneration: 'bad' }, { defaultGeneration: actor }, { expectedVersion: -1 }, { expectedVersion: 1 },
    { loadedVersion: null }, { loadedVersion: 1 }, { inventory: null }, { generations: [initial, initial] },
    { generations: Array.from({ length: 17 }, (_, index) => ({ ...initial, generation: `20000000-0000-4000-8000-${String(index+1).padStart(12,'0')}` })) },
    { rollbackTargets: 'invalid' }, { rollbackTargets: [1] }, { rollbackTargets: Array(34).fill(0) }, { dispatchEnabled: null },
    { stoppedProviders: '' }, { stoppedProviders: ['/private/path'] }, { stoppedProviders: Array(129).fill('provider') },
    { selected: { ...activation, generation: actor } }, { selected: stage }, { selected: activation },
    ...[{ version: 0 }, { version: null }, { generation: 'id' }, { inventory: 'bad' }, { action: null }, { action: 'other' }].map(
      fields => ({ latest: { ...stage, ...fields } })),
    ...[{ generation: 'bad' }, { revision: 'bad' }, { profile: '' }, { routing: '' }, { hasEnrolledFallback: 1 },
      { roles: false }, { roles: ['bad/role'] }, { roles: Array(17).fill('Role') }, { providers: Array(33).fill(disabled) }]
      .map(fields => ({ generations: [initial, { ...candidate, ...fields }] })),
    ...[{ provider: '/folder/private' }, { model: false }, { modelRevision: false }, { enabled: 'true' }, { funding: null },
      { location: null }, { adapter: false }, { credentialMechanism: false }, { evidenceRevision: 'bad' }, { inputTokens: 0 },
      { inputTokens: '5' }, { inputTokens: 65537 }, { outputTokens: 0 }, { outputTokens: '3' }, { outputTokens: 8193 },
      { qualification: null }, { executionMode: 'FullTools' }, { enrolledRoles: false }, { enrolledRoles: ['bad/role'] },
      { enrolledRoles: Array(17).fill('Default') }, { qualifiedAtUtc: 'invalid' }, { statusExpiresAtUtc: 42 }].map(
      fields => ({ generations: [initial, { ...candidate, providers: [{ ...qualified, ...fields }] }] })),
  ];
  for (const change of bad) expect(() => providerConfiguration({ ...page, ...change })).toThrow();
});

it('validates, stages, activates and rolls back the exact enrolled model without changing the running view early', async () => {
  let current: Record<string, unknown> = page;
  const changes: Array<{ action: string; body: Record<string, unknown> }> = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input)).pathname;
    if (path === '/api/v1/platform/provider-configuration') return reply(current);
    const action = path.split('/').at(-1)!;
    const body = JSON.parse(String(init?.body));
    changes.push({ action, body });
    if (action === 'plan') return reply({ version: 1, expectedVersion: 0, inventory, generation: alternate,
      revision: newRevision, planDigest: seal, restartRequired: true });
    const event = { actor, operation: body.operation, inventory, sourceVersion: body.sourceVersion ?? 0,
      ...(action === 'stage' ? { ...stage, revision: newRevision } : action === 'activate' ?
        { ...activation, revision: newRevision } : { version: 3, generation: base, revision: initialRevision, action }) };
    current = { ...current, latest: event, expectedVersion: event.version,
      ...(action === 'stage' ? {} : { selected: event, rollbackTargets: action === 'activate' ? [{ version: 0, generation: base, revision: initialRevision }] :
        [{ version: 2, generation: alternate, revision: newRevision }, { version: 0, generation: base, revision: initialRevision }] }) };
    return reply(event, 201);
  });
  show();
  await screen.findByText('old-provider');
  fireEvent.change(screen.getByLabelText('Enrolled provider configuration'), { target: { value: alternate } });
  expect(screen.getByText('exact-model-v2')).toBeTruthy();
  expect(screen.getByText('gateway-bearer')).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Stage provider configuration' })).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'Validate provider configuration' }));
  await screen.findByRole('button', { name: 'Stage provider configuration' });
  confirm('Stage provider configuration');
  await screen.findByRole('button', { name: 'Activate provider configuration' });
  confirm('Activate provider configuration');
  await screen.findByText('The selected configuration awaits Worker restart.');
  fireEvent.change(screen.getByLabelText('Provider rollback version'), { target: { value: '0' } });
  confirm('Roll back provider configuration');
  await screen.findByText('Recorded rollback as version 3.');
  expect(changes.map(({ action, body }) => [action, body.expectedVersion, body.generation, body.planDigest, body.sourceVersion])).toEqual([
    ['plan', 0, alternate, undefined, undefined], ['stage', 0, alternate, seal, undefined],
    ['activate', 1, null, undefined, 1], ['rollback', 2, null, undefined, 0],
  ]);
});

it('retains an exact retry after a lost reply and hides configuration on withdrawal', async () => {
  let allowed = true;
  let attempts = 0;
  const transfers: Record<string, unknown>[] = [];
  const stages = { ...page, latest: stage, expectedVersion: 1 };
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    if (new URL(String(input)).pathname.endsWith('/activate')) {
      const body = JSON.parse(String(init?.body));
      transfers.push(body);
      return ++attempts === 1 ? reply(null, 503) : reply({ ...activation, actor, sourceVersion: 1,
        operation: body.operation, revision: newRevision });
    }
    return reply(stages, allowed ? 200 : 403);
  });
  show(new Set(['installation.engineering.activate']));
  await screen.findByRole('button', { name: 'Activate provider configuration' });
  expect(screen.queryByRole('button', { name: 'Validate provider configuration' })).toBeNull();
  confirm('Activate provider configuration');
  fireEvent.click(await screen.findByRole('button', { name: 'Retry exact provider change' }));
  await screen.findByText('Recorded activate as version 2.');
  expect(transfers).toHaveLength(2);
  expect(transfers[0]).toEqual(transfers[1]);
  allowed = false;
  fireEvent.click(screen.getByRole('button', { name: 'Refresh provider configuration' }));
  await waitFor(() => expect(screen.queryByText('old-provider')).toBeNull());
});

it('shows deployment-managed configuration without mutation controls', async () => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(reply({ ...page, owner: 'deployment', inventory: null }));
  show();
  await screen.findByText('The deployment owns provider and model configuration.');
  expect(screen.queryByRole('button', { name: 'Validate provider configuration' })).toBeNull();
});

it('rejects a rollback receipt that changes the enrolled destination for the chosen source', async () => {
  const chosen = { version: 4, generation: base, inventory, action: 'rollback' };
  const current = { ...page, latest: chosen, selected: chosen, expectedVersion: 4, loadedVersion: 4,
    rollbackTargets: [{ version: 2, generation: alternate, revision: newRevision }, { version: 0, generation: base, revision: initialRevision }] };
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    if (!new URL(String(input)).pathname.endsWith('/rollback')) return reply(current);
    const body = JSON.parse(String(init?.body));
    expect(body.sourceVersion).toBe(2);
    return reply({ ...chosen, version: 5, revision: initialRevision, actor, sourceVersion: 2, operation: body.operation });
  });
  show(new Set(['installation.engineering.rollback']));
  await screen.findByText('old-provider');
  expect(screen.getByText('Dispatch Enabled').nextElementSibling?.textContent).toBe('No');
  fireEvent.change(screen.getByLabelText('Provider rollback version'), { target: { value: '2' } });
  confirm('Roll back provider configuration');
  expect((await screen.findByRole('alert')).textContent).toBe('Provider configuration could not be verified.');
  expect(screen.queryByText('Recorded rollback as version 5.')).toBeNull();
});

it('shows effective subscription input limits and verifies the revision and saved values', async () => {
  const route = '/api/v1/platform/provider-configuration/input-limits';
  const original = { provider: 'subscription-fixture', maximumWords: 2000, maximumSerializedBytes: 16384, source: 'default' };
  let current = { version: 1, revision: 0, routes: [original] };
  const requests: Record<string, unknown>[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    if (new URL(String(input)).pathname !== route) return reply(page);
    if (init?.method !== 'POST') return reply(current);
    const body = JSON.parse(String(init.body));
    requests.push(body);
    if (requests.length === 1) return reply({ ...current, revision: 1 });
    current = { ...current, revision: 1, routes: [{ ...original, maximumWords: body.maximumWords, source: 'route' }] };
    return reply(current);
  });
  show(new Set([providerConfigurationGrant]));
  await screen.findByRole('heading', { name: 'Subscription input limits' });
  expect(screen.getByText('Default')).toBeTruthy();
  const words = screen.getByLabelText('Maximum input words');
  const save = () => screen.getByRole<HTMLButtonElement>('button', { name: 'Save installation input limits' });
  fireEvent.change(words, { target: { value: '262145' } });
  expect(save().disabled).toBe(true);
  fireEvent.change(words, { target: { value: '1500' } });
  confirm('Save installation input limits');
  expect((await screen.findByRole('alert')).textContent).toBe('Provider configuration could not be verified.');
  confirm('Save installation input limits');
  await screen.findByText('Installation route');
  expect(requests).toEqual(Array(2).fill({ version: 1, operation: requests[0]?.operation, expectedRevision: 0,
    provider: original.provider, maximumWords: 1500, maximumSerializedBytes: 16384 }));
});
