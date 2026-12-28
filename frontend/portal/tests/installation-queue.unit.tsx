import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { InstallationAdministration, useInstallation } from '../src/pages/installation';
import { queueGrant, queueObservation } from '../src/pages/installation-queue';

const principal = '10000000-0000-4000-8000-000000000001';
const snapshot = { version: 1, observedAtUtc: '2026-12-09T10:00:00.1234567+00:00',
  ready: true, capacity: 5, queuedChecks: 0, completedChecks: 3 };
const session = () => ({ canReadIdentity: true, principal, secret: 'fixture', life: new AbortController() });
const caps = (...operations: string[]) => ({ principal, identityKind: 'user', authorizationVersion: 1,
  workspace: null, installationGrants: operations.map(operation => ({ operation, scope: 'installation', revision: 'a'.repeat(64) })) });
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });

function Page({ login }: { login: ReturnType<typeof session> }) {
  const access = useInstallation(login);
  return access && <InstallationAdministration access={access}/>;
}

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('accepts only bounded coherent queue facts and projects away identifiers', () => {
  expect(queueObservation({ ...snapshot, taskId: principal, workspaceId: principal })).toEqual({
    observedAtUtc: snapshot.observedAtUtc, ready: true, capacity: 5, queuedChecks: 0, completedChecks: 3,
  });
  for (const invalid of [{ version: 2 }, { capacity: 0 }, { capacity: 4097 }, { capacity: '5' },
    { queuedChecks: -1 }, { completedChecks: 0.5 }, { queuedChecks: 3 }, { ready: 1 },
    { observedAtUtc: null }, { observedAtUtc: '2026-12-09' },
    { observedAtUtc: '2026-12-09T10:00:00+01:00' }, { observedAtUtc: '2026-26-09T10:00:00Z' }]) {
    expect(() => queueObservation({ ...snapshot, ...invalid })).toThrow();
  }
});

it('loads the queue only with its verified installation grant', async () => {
  const paths: string[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async request => {
    const path = new URL(String(request)).pathname;
    paths.push(path);
    return path === '/api/v1/session/capabilities'
      ? response(caps('installation.observability.read'))
      : response({ ready: true, observedAtUtc: snapshot.observedAtUtc, measurement: null });
  });
  render(<Page login={session()}/>);
  await screen.findByText('Installation health');
  await waitFor(() => expect(paths).toEqual(['/api/v1/session/capabilities', '/api/v1/platform/observability']));
  expect(screen.queryByText('Installation diagnostic queue')).toBeNull();
});

it('refreshes aggregate counts without machine controls and clears them during outages', async () => {
  let status = 200;
  let page = snapshot;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (request, init) => {
    const path = new URL(String(request)).pathname;
    if (path === '/api/v1/session/capabilities') return response(caps(queueGrant));
    expect(path).toBe('/api/v1/platform/queue');
    expect(init?.method ?? 'GET').toBe('GET');
    expect(init?.body).toBeUndefined();
    return response(page, status);
  });
  render(<Page login={session()}/>);
  await screen.findByText('Ready');
  expect(screen.getByText('Queued checks').parentElement?.textContent).toBe('Queued checks0');
  expect(screen.getByText('Completed checks').parentElement?.textContent).toBe('Completed checks3');
  expect(screen.getByText('Queue capacity').parentElement?.textContent).toBe('Queue capacity5');
  const getButton = () => screen.getByRole('button', { name: 'Refresh queue observation' });
  expect(screen.getAllByRole('button')).toEqual([getButton()]);
  expect(screen.queryByRole('textbox')).toBeNull();

  status = 503;
  fireEvent.click(getButton());
  await screen.findByRole('alert');
  expect(screen.queryByText('Queued checks')).toBeNull();

  page = { ...snapshot, ready: false, queuedChecks: 1 };
  status = 200;
  fireEvent.click(getButton());
  await screen.findByText('Stopped');
  expect(screen.getByText('Queued checks').parentElement?.textContent).toBe('Queued checks1');
});

it('withdraws the queue panel after the current installation grant is removed', async () => {
  let permitted = true;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async request =>
    new URL(String(request)).pathname === '/api/v1/session/capabilities'
      ? response(permitted ? caps(queueGrant) : caps())
      : response(snapshot, permitted ? 200 : 403));
  render(<Page login={session()}/>);
  await screen.findByText('Completed checks');
  permitted = false;
  fireEvent.click(screen.getByRole('button', { name: 'Refresh queue observation' }));
  await waitFor(() => expect(screen.queryByText('Installation diagnostic queue')).toBeNull());
  expect(screen.queryByText('Completed checks')).toBeNull();
});
