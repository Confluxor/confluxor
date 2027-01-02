// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://portal.example/"}
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { PersonalProviderEvidence } from '../src/pages/personal-provider-evidence';
import { WorkspaceProviders } from '../src/pages/workspace-providers';

const WORKSPACE = '40000000-0000-0000-0000-000000000001';
const TASK = '40000000-0000-0000-0000-000000000010';
const RUN = '40000000-0000-0000-0000-000000000020';
const JOB = '40000000-0000-0000-0000-000000000030';
const DISPATCH = '40000000-0000-0000-0000-000000000040';
const INSTALL_REV = 'a'.repeat(64);
const NOW = '2026-12-28T00:00:00Z';

const evidencePath = `/api/v1/workspaces/${WORKSPACE}/self/provider-evidence`;
const policyPath = `/api/v1/configuration/workspaces/${WORKSPACE}/providers/eligibility`;

function mountScoped(node: React.ReactNode) {
  const life = new AbortController();
  const boundary = createScope('synthetic-token', WORKSPACE, () => undefined, life.signal);
  render(<DataScope scope={boundary.scope}>{node}</DataScope>);
  return () => {
    life.abort();
    boundary.dispose();
  };
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const unavailableEvidence = () => ({
  workspace: WORKSPACE,
  task: TASK,
  run: RUN,
  watermark: NOW,
  nextAfter: null,
  coverage: 'operational-window-personal-run-provider-evidence',
  suppression: 'unattributed-and-other-recipients-excluded',
  rows: [{
    job: JOB,
    dispatch: DISPATCH,
    provider: 'fixture-provider',
    model: 'fixture-model',
    modelRevision: 'rev-1',
    providerOutcome: 'ProviderUnavailable',
    observedAtUtc: NOW,
  }],
});

const policy = {
  version: 1,
  workspace: WORKSPACE,
  revision: 0,
  installationRevision: INSTALL_REV,
  operation: null,
  allowedProviderRefs: null,
  eligibleProviderRefs: ['fixture-provider'],
  effectiveProviderRefs: ['fixture-provider'],
};

let dispose: (() => void) | undefined;
afterEach(() => {
  cleanup();
  dispose?.();
  dispose = undefined;
  vi.restoreAllMocks();
});

it('shows an error alert when provider evidence is unavailable (503) and recovers on retry', async () => {
  let available = false;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const url = new URL(String(input), location.origin);
    if (url.pathname === evidencePath) {
      return available ? json(unavailableEvidence()) : json({}, 503);
    }
    return json({}, 404);
  });

  dispose = mountScoped(<PersonalProviderEvidence task={TASK} run={RUN}/>);
  expect(await screen.findByRole('alert')).toBeTruthy();
  expect(screen.queryByRole('table', { name: 'Personal provider evidence' })).toBeNull();

  available = true;
  fireEvent.click(screen.getByRole('button', { name: 'Refresh provider evidence' }));
  expect(await screen.findByText('ProviderUnavailable')).toBeTruthy();
  expect(screen.queryByRole('alert')).toBeNull();
});

it('renders Unknown for missing provider and model metadata rather than guessing values', async () => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(json({
    ...unavailableEvidence(),
    rows: [{
      job: JOB,
      dispatch: DISPATCH,
      provider: null,
      model: null,
      modelRevision: null,
      providerOutcome: null,
      observedAtUtc: NOW,
    }],
  }));

  dispose = mountScoped(<PersonalProviderEvidence task={TASK} run={RUN}/>);
  const table = await screen.findByRole('table', { name: 'Personal provider evidence' });
  const cells = table.querySelectorAll('tbody td');
  expect(cells[2]?.textContent).toBe('Unknown');
  expect(cells[3]?.textContent).toBe('Unknown');
  expect(cells[4]?.textContent).toBe('Unknown');
  expect(cells[5]?.textContent).toBe('Unknown');
});

it('shows an error and hides provider controls when eligibility is unavailable (503), then recovers on refresh', async () => {
  let available = false;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const url = new URL(String(input), location.origin);
    if (url.pathname === policyPath) return available ? json(policy) : json({}, 503);
    return json({}, 404);
  });

  dispose = mountScoped(<WorkspaceProviders workspace={WORKSPACE}/>);
  fireEvent.click(screen.getByRole('button', { name: 'View provider policy' }));
  expect(await screen.findByRole('alert')).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Save provider restriction' })).toBeNull();
  expect(screen.queryByText('fixture-provider')).toBeNull();

  available = true;
  fireEvent.click(screen.getByRole('button', { name: 'Refresh provider policy' }));
  expect(await screen.findByText(/Effective providers: fixture-provider/)).toBeTruthy();
  expect(screen.getByRole('button', { name: 'Save provider restriction' })).toBeTruthy();
});

it('clears stale provider policy data if a refresh returns 503', async () => {
  let available = true;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const url = new URL(String(input), location.origin);
    if (url.pathname === policyPath) return available ? json(policy) : json({}, 503);
    return json({}, 404);
  });

  dispose = mountScoped(<WorkspaceProviders workspace={WORKSPACE}/>);
  fireEvent.click(screen.getByRole('button', { name: 'View provider policy' }));
  expect(await screen.findByText(/Effective providers: fixture-provider/)).toBeTruthy();

  available = false;
  fireEvent.click(screen.getByRole('button', { name: 'Refresh provider policy' }));
  expect(await screen.findByRole('alert')).toBeTruthy();
  expect(screen.queryByText(/Effective providers: fixture-provider/)).toBeNull();
  expect(screen.queryByRole('button', { name: 'Save provider restriction' })).toBeNull();
});

it('clears stale provider evidence if a refresh returns 503', async () => {
  let available = true;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async () => available ? json(unavailableEvidence()) : json({}, 503));

  dispose = mountScoped(<PersonalProviderEvidence task={TASK} run={RUN}/>);
  expect(await screen.findByText('ProviderUnavailable')).toBeTruthy();

  available = false;
  fireEvent.click(screen.getByRole('button', { name: 'Refresh provider evidence' }));
  expect(await screen.findByRole('alert')).toBeTruthy();
  expect(screen.queryByRole('table', { name: 'Personal provider evidence' })).toBeNull();
});
