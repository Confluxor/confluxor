import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { EngineeringRouting, routingView } from '../src/pages/engineering-routing';
import { createScope, DataScope } from '../src/session';

const actor = '10000000-0000-4000-8000-000000000001';
const base = '20000000-0000-4000-8000-000000000001';
const target = '30000000-0000-4000-8000-000000000001';
const inventory = 'a'.repeat(64);
const revision = 'b'.repeat(64);
const running = { generation: base, revision, roleBindings: [{ role: 'author', provider: 'fixture-a', model: 'model-v1' }],
  routeOrder: { priority: 'Provider', preferredProvider: 'fixture-a' } };
const choice = { generation: target, revision, roleBindings: [{ role: 'author', provider: 'fixture-b', model: null }],
  routeOrder: { priority: 'Provider', preferredProvider: 'fixture-b' } };
const page = { version: 1, profile: 'engineering', expectedVersion: 0, loadedVersion: 0, inventory,
  selectedGeneration: base, runningGeneration: base, runningRevision: running.revision,
  roleBindings: running.roleBindings, routeOrder: running.routeOrder, choices: [choice] };
const reply = (value: unknown) => new Response(JSON.stringify(value));

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('rejects malformed or duplicate approved variants and withholds private input', () => {
  const projected = routingView({ ...page, workspace: actor, choices: [{ ...choice, credential: 'private' }] });
  expect(projected).not.toHaveProperty('workspace');
  expect(projected.choices[0]).not.toHaveProperty('credential');
  for (const change of [{ profile: 'other' }, { version: 2 }, { loadedVersion: 1 }, { choices: [choice, choice] },
    { runningGeneration: null }, { choices: [{ ...choice, generation: base }] },
    { choices: [{ ...choice, routeOrder: { priority: 'Provider', preferredProvider: 7 } }] },
    { choices: [{ ...choice, roleBindings: [{ role: 'author', provider: 'https://foo?value', model: null }] }] }])
    expect(() => routingView({ ...page, ...change })).toThrow();
});

it('binds portal routing activation to the exact declaration and preserves the running view until restart', async () => {
  let current = page;
  const requests: Record<string, unknown>[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input)).pathname;
    if (path.endsWith('/engineering')) return reply(current);
    const effect = path.split('/').at(-1);
    const body = JSON.parse(String(init?.body));
    requests.push(body);
    const generationVersion = Number(body.expectedVersion) + 1;
    current = { ...current, expectedVersion: generationVersion,
      ...(effect === 'activate' ? { selectedGeneration: target, choices: [] } : {}) };
    return reply({ ...body, actor, effect, generationVersion, generation: target, revision, inventory,
      restartRequired: effect === 'activate' });
  });
  const { scope } = createScope('routing-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><EngineeringRouting manage actor={actor}/></DataScope>);
  fireEvent.change(await screen.findByLabelText('Approved routing variant'), { target: { value: target } });
  function confirm(label: string) {
    HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    HTMLDialogElement.prototype.close = function () { this.open = false; };
    fireEvent.click(screen.getByRole('button', { name: label }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  }
  confirm('Declare routing variant');
  await screen.findByRole('button', { name: 'Activate routing variant' });
  confirm('Activate routing variant');
  await screen.findByText('The selected routing variant awaits Worker restart.');
  const [declared, activated] = requests;
  if (!declared || !activated) throw new Error('Expected both routing requests.');
  expect(activated).toMatchObject({ target, declaration: declared.operation, sourceVersion: 1, expectedBase: base });
  expect(screen.getAllByText('fixture-a').length).toBeGreaterThan(0);
});
