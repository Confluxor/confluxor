import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { EngineeringRouting, executionView } from '../src/pages/engineering-routing';
import { createScope, DataScope } from '../src/session';

const actor = '10000000-0000-4000-8000-000000000001';
const base = '20000000-0000-4000-8000-000000000001';
const target = '30000000-0000-4000-8000-000000000001';
const inventory = 'a'.repeat(64);
const revision = 'b'.repeat(64);
const running = { generation: base, revision, mechanism: 'declarative', partitionSize: 0 };
const choice = { generation: target, revision, mechanism: 'declarative-parallel-author', partitionSize: 1 };
const page = { version: 1, profile: 'engineering', expectedVersion: 0, loadedVersion: 0, inventory,
  selectedGeneration: base, runningGeneration: base, running, choices: [choice],
  operatingSystem: 'linux', architecture: 'x64', topology: 'worker-managed', readinessScope: 'management-listener', managementReady: false };

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('validates execution mechanism, partition and listener readiness without exposing source paths', () => {
  const projected = executionView({ ...page, choices: [{ ...choice, paths: ['src/private.py'] }] });
  expect(projected.host).toMatchObject({ topology: 'worker-managed', readinessScope: 'management-listener', managementReady: false });
  expect(projected.choices[0]).not.toHaveProperty('paths');
  for (const change of [{ choices: [{ ...choice, partitionSize: 0 }] },
    { choices: [{ ...choice, partitionSize: 33 }] }, { running: { ...running, generation: target } },
    { managementReady: 'true' }, { readinessScope: 'guest' }, { topology: '/private/path' }])
    expect(() => executionView({ ...page, ...change })).toThrow();
});

it('uses the exact execution declaration for portal activation and reports pending Worker restart', async () => {
  let current = page;
  const requests: Record<string, unknown>[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input)).pathname;
    expect(path).toMatch(/^\/api\/v1\/configuration\/installation\/execution\/engineering/);
    const effect = path.split('/').at(-1);
    if (effect === 'engineering') return Response.json(current);
    const body = JSON.parse(String(init?.body));
    requests.push(body);
    const generationVersion = Number(body.expectedVersion) + 1;
    current = { ...current, expectedVersion: generationVersion,
      ...(effect === 'activate' ? { selectedGeneration: target, choices: [] } : {}) };
    return Response.json({ ...body, actor, effect, generationVersion, generation: target, revision, inventory,
      restartRequired: effect === 'activate' });
  });
  const { scope } = createScope('execution-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><EngineeringRouting manage actor={actor} execution/></DataScope>);
  fireEvent.change(await screen.findByLabelText('Approved execution variant'), { target: { value: target } });
  function confirm(label: string) {
    HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    HTMLDialogElement.prototype.close = function () { this.open = false; };
    fireEvent.click(screen.getByRole('button', { name: label }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  }
  confirm('Declare execution variant');
  await screen.findByRole('button', { name: 'Activate execution variant' });
  confirm('Activate execution variant');
  await screen.findByText('The selected execution variant awaits Worker restart.');
  const [declared, activated] = requests;
  if (!declared || !activated) throw new Error('Expected both execution operations.');
  expect(activated).toMatchObject({ target, declaration: declared.operation, sourceVersion: 1, expectedBase: base });
  expect(screen.getByText('declarative')).toBeTruthy();
});
