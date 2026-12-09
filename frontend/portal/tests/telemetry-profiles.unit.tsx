import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { InstallationTelemetryProfiles, telemetryProfileView } from '../src/pages/telemetry-profiles';
import { createScope, DataScope } from '../src/session';

const actor = '10000000-0000-4000-8000-000000000001';
const base = '10000000-0000-4000-8000-000000000002';
const next = '10000000-0000-4000-8000-000000000003';
const inventory = 'a'.repeat(64);
const revision = 'b'.repeat(64);
const running = { sampleSeconds: 10, traceSamplePercent: 100, retentionDays: 7, exportConfigured: false };
const profiles = [{ generation: base, revision, sampling: running },
  { generation: next, revision, sampling: { ...running, sampleSeconds: 20, traceSamplePercent: 0 } }];
const page = { schemaVersion: 1, owner: 'managed', version: 0, loadedVersion: 0, inventory,
  selectedGeneration: base, runningGeneration: base, running, profiles, stage: null, rollbacks: [] };

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('withholds invalid telemetry authority, provenance and sampling configurations', () => {
  expect(telemetryProfileView({ schemaVersion: 1, owner: 'deployment', inventory: null, running: null }, actor).owner).toBe('deployment');
  for (const change of [
    { schemaVersion: 2 }, { inventory: 'invalid' }, { running: null }, { runningGeneration: null }, { loadedVersion: 1 },
    { profiles: [profiles[0], profiles[0]] }, { profiles: [profiles[1]] },
    { profiles: [{ ...profiles[0], sampling: { ...running, retentionDays: 6 } }, profiles[1]] },
    { profiles: [{ ...profiles[0], sampling: { ...running, exportConfigured: true } }, profiles[1]] },
    { selectedGeneration: '10000000-0000-4000-8000-000000000004' },
    { stage: { version: 1, operation: next, actor: base, action: 'stage', sourceVersion: 0, inventory, generation: next, revision } },
    { running: { ...running, sampleSeconds: 30 } }, { rollbacks: [{ version: 4, generation: next }] },
    { running: { ...running, sampleSeconds: 0 } }, { running: { ...running, traceSamplePercent: 101 } },
    { running: { ...running, exportConfigured: 'yes' } }, { running: { ...running, retentionDays: 0 } },
  ]) expect(() => telemetryProfileView({ ...page, ...change }, actor)).toThrow();
});

it('uses the exact CLI-compatible stage, activation and rollback versions while showing running sampling', async () => {
  let state: Record<string, unknown> = page;
  const changes: Record<string, unknown>[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => {
    const pathname = new URL(String(url)).pathname;
    if (pathname.endsWith('/operations')) return Response.json(state);
    const action = pathname.split('/').at(-1);
    const body = JSON.parse(String(init?.body));
    changes.push(body);
    const generation = action === 'rollback' ? base : next;
    const receipt = { ...body, action, actor, inventory, generation, revision, version: body.expectedVersion + 1 };
    state = { ...state, version: receipt.version,
      ...(action === 'stage' ? { stage: receipt } : { stage: null, selectedGeneration: generation }),
      ...(action === 'activate' ? { rollbacks: [{ version: 0, generation: base }] } :
        action === 'rollback' ? { rollbacks: [{ version: 2, generation: next }] } : {}) };
    return Response.json(receipt);
  });
  const { scope } = createScope('telemetry-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><InstallationTelemetryProfiles manage actor={actor}/></DataScope>);
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  async function confirm(label: string) {
    fireEvent.click(await screen.findByRole('button', { name: label }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  }
  fireEvent.change(await screen.findByLabelText('Approved telemetry profile'), { target: { value: next } });
  await confirm('Stage telemetry profile');
  await confirm('Activate telemetry profile');
  await screen.findByText('The selected profile awaits Worker restart.');
  expect(screen.getByText('10')).toBeTruthy();
  fireEvent.change(await screen.findByLabelText('Prior telemetry profile'), { target: { value: '0' } });
  await confirm('Roll back telemetry profile');
  expect(changes).toMatchObject([
    { expectedVersion: 0, sourceVersion: 0, generation: next },
    { expectedVersion: 1, sourceVersion: 1, generation: null },
    { expectedVersion: 2, sourceVersion: 0, generation: null },
  ]);
});


it('shows deployment-owned sampling without write controls', async () => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(Response.json({
    schemaVersion: 1, owner: 'deployment', inventory: null, running,
  }));
  const { scope } = createScope('external-telemetry-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><InstallationTelemetryProfiles manage={false} actor={actor}/></DataScope>);
  await screen.findByText('The deployment owns this profile.');
  expect(screen.queryByRole('button', { name: 'Stage telemetry profile' })).toBeNull();
});
