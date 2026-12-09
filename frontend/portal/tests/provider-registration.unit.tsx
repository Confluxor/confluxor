import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { installationGrants } from '../src/pages/installation';
import { ProviderRegistration, providerRegistrationManage, providerRegistrationRead, registrationReceipt, registrationState } from '../src/pages/provider-registration';
import { createScope, DataScope } from '../src/session';

const actor = '10000000-0000-4000-8000-000000000001';
const base = '20000000-0000-4000-8000-000000000001';
const candidate = '30000000-0000-4000-8000-000000000001';
const inventory = 'a'.repeat(64);
const revision = 'b'.repeat(64);
const choice = { provider: 'fixture:qualified/model', generation: candidate, action: 'register', revision, model: 'fixture-model' } as const;
const page = { version: 1, expectedVersion: 0, loadedVersion: 0, inventory, selectedGeneration: base,
  runningGeneration: base, choices: [choice] };
const reply = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
const route = '/api/v1/platform/provider-registrations';

function show(manage: boolean) {
  const { scope } = createScope('fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><ProviderRegistration manage={manage} actor={actor}/></DataScope>);
}
function confirm(label: string) {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  fireEvent.click(screen.getByRole('button', { name: label }));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
}
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('keeps provider registration authority separate from existing provider configuration', () => {
  function caps(operations: string[], manageRevision = inventory) {
    return { principal: actor, identityKind: 'user', authorizationVersion: 1, workspace: null,
      installationGrants: operations.map(operation => ({ scope: 'installation', operation,
        revision: operation === providerRegistrationManage ? manageRevision : inventory })) };
  }
  expect(installationGrants(caps(['installation.providers.configure',providerRegistrationManage]), actor).has(providerRegistrationManage)).toBe(false);
  expect(installationGrants(caps([providerRegistrationRead,providerRegistrationManage]), actor).has(providerRegistrationManage)).toBe(true);
  expect(installationGrants(caps([providerRegistrationRead,providerRegistrationManage], revision), actor).has(providerRegistrationManage)).toBe(false);
});

it('decodes only approved provider transitions and refuses substituted receipts', () => {
  expect(registrationState({ ...page, recipient: 'private', choices: [{ ...choice, credential: 'private' }] }).choices).toEqual([choice]);
  expect(registrationState({ ...page, choices: [{ ...choice, model: null }, { ...choice, action: 'disable', generation: actor }] }).choices).toHaveLength(2);
  for (const bad of [{ version: 2 }, { expectedVersion: null }, { loadedVersion: -1 }, { loadedVersion: 1 },
    { inventory: inventory.toUpperCase() }, { inventory: 'wrong' }, { selectedGeneration: 'wrong' }, { runningGeneration: base.slice(1) },
    { choices: [choice, choice] }, { choices: Array(16).fill(choice) }, { choices: null },
    ...[{ provider: 'https://x?query' }, { provider: null }, { action: 'unknown' }, { action: false },
      { generation: base }, { generation: null }, { model: false }, { model: 'unsafe/path' }, { revision: revision.toUpperCase() },
      { revision: 'invalid' }].map(part => ({ choices: [{ ...choice, ...part }] }))]) {
    expect(() => registrationState({ ...page, ...bad })).toThrow();
  }
  const body = { operation: actor, expectedVersion: 0, expectedInventory: inventory, expectedBase: base,
    provider: choice.provider, action: choice.action, target: candidate, declaration: null, sourceVersion: null };
  const request = { effect: 'declare', choice, body } as const;
  const observed = { version: 1, operation: actor, actor, provider: body.provider, action: body.action, effect: request.effect,
    generationVersion: 1, generation: candidate, revision, inventory, expectedBase: base, declaration: null, sourceVersion: null,
    restartRequired: false };
  expect(registrationReceipt(observed, request, actor)).toMatchObject({ effect: 'declare', version: 1 });
  for (const bad of [{ version: 2 }, { operation: base }, { actor: base }, { generation: base }, { expectedBase: candidate },
    { action: 'disable' }, { provider: 'other' }, { effect: 'activate' }, { generationVersion: 2 }, { inventory: revision },
    { revision: inventory }, { sourceVersion: 1 }, { declaration: actor }, { restartRequired: true }]) {
    expect(() => registrationReceipt({ ...observed, ...bad }, request, actor)).toThrow();
  }
});

it('declares and activates the same qualified provider with explicit restart semantics', async () => {
  let current = page;
  const calls: Record<string, unknown>[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input)).pathname;
    if (path === route) return reply(current);
    const effect = path.split('/').at(-1);
    const body = JSON.parse(String(init?.body));
    calls.push({ ...body, effect });
    const generationVersion = Number(body.expectedVersion) + 1;
    current = { ...current, expectedVersion: generationVersion,
      ...(effect === 'activate' ? { selectedGeneration: candidate, choices: [] } : {}) };
    return reply({ ...body, actor, effect, generationVersion, generation: candidate, revision, inventory,
      restartRequired: effect === 'activate' }, 201);
  });
  show(true);
  const selector = await screen.findByLabelText('Approved provider transition');
  expect(screen.queryByRole('button', { name: 'Activate provider transition' })).toBeNull();
  fireEvent.change(selector, { target: { value: candidate } });
  confirm('Declare provider transition');
  await screen.findByText('Recorded provider declare at version 1.');
  await screen.findByRole('button', { name: 'Activate provider transition' });
  confirm('Activate provider transition');
  await screen.findByText('The selected provider configuration awaits Worker restart.');
  const [declared, activated] = calls;
  if (!declared || !activated) throw new Error('Missing provider change requests.');
  expect(declared).toMatchObject({ provider: choice.provider, target: candidate, expectedBase: base, sourceVersion: null, action: 'register' });
  expect(activated).toMatchObject({ provider: choice.provider, target: candidate, expectedBase: base, sourceVersion: 1,
    declaration: declared.operation, expectedVersion: 1 });
  expect(activated.operation).not.toBe(declared.operation);
});

it('retries a failed declaration with the exact operation and keeps read-only registration separate', async () => {
  const bodies: string[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input, init) => {
    if (new URL(String(input)).pathname === route) return reply(page);
    const raw = String(init?.body);
    bodies.push(raw);
    if (bodies.length === 1) return reply({}, 503);
    const body = JSON.parse(raw);
    return reply({ ...body, actor, effect: 'declare', generationVersion: 1, generation: candidate, revision, inventory,
      restartRequired: false }, 201);
  });
  show(false);
  await screen.findByText('Running Generation');
  expect(screen.queryByLabelText('Approved provider transition')).toBeNull();
  cleanup();
  show(true);
  fireEvent.change(await screen.findByLabelText('Approved provider transition'), { target: { value: candidate } });
  confirm('Declare provider transition');
  await screen.findByRole('alert');
  fireEvent.click(screen.getByRole('button', { name: 'Retry exact provider registration change' }));
  await waitFor(() => expect(bodies).toHaveLength(2));
  expect(bodies[0]).toBe(bodies[1]);
  fireEvent.click(screen.getByRole('button', { name: 'Refresh provider registrations' }));
});
