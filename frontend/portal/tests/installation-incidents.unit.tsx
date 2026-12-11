import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { InstallationAdministration, useInstallation } from '../src/pages/installation';
import { incidentGrant, incidentObservation } from '../src/pages/installation-incidents';

const principal = '10000000-0000-4000-8000-000000000001';
const asOf = '2026-12-09T10:00:00.1234567+00:00';
const series = (value: number | null) => [{ name: 'active-incidents', value }];
const page = { version: 1, scope: 'installation', series: series(0), unit: 'incidents',
  fromUtc: '2026-12-09T09:58:00.1234567+00:00', untilUtc: asOf, asOfUtc: asOf,
  coverage: 'current', suppression: 'none', evidenceLinks: [] };
const session = () => ({ canReadIdentity: true, principal, secret: 'fixture', life: new AbortController() });
const caps = (...operations: string[]) => ({ principal, identityKind: 'user', authorizationVersion: 1, workspace: null,
  installationGrants: operations.map(operation => ({ operation, scope: 'installation', revision: 'a'.repeat(64) })) });
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });

function Page({ login }: { login: ReturnType<typeof session> }) {
  const access = useInstallation(login);
  return access && <InstallationAdministration access={access}/>;
}

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('decodes bounded installation incident counts and keeps unavailable values unknown', () => {
  expect(incidentObservation({ ...page, workspace: principal, rule: principal })).toEqual({ coverage: 'current', asOf, active: 0 });
  for (const coverage of ['unavailable', 'awaiting-evaluation', 'stale', 'insufficient-evidence', 'capacity-exceeded'])
    expect(incidentObservation({ ...page, coverage, series: series(null), suppression: 'withheld' }).active).toBeNull();
  for (const invalid of [{ version: 2 }, { scope: 'workspace' }, { unit: 'USD' }, { coverage: 'constructor' },
    { coverage: null }, { series: [] }, { series: null }, { evidenceLinks: null }, { evidenceLinks: ['https://example.invalid'] },
    { coverage: 'stale' }, { coverage: 'stale', series: series(null) }, { suppression: 'withheld' }, { series: series(null) },
    { series: series(-1) }, { series: series(33) }, { series: series(1.5) }, { series: [{name:'wrong', value:1}] },
    { series: [{name:'active-incidents', value:'0'}] }, { fromUtc: asOf }, { fromUtc: null },
    { fromUtc: '2026-25-09T09:58:00Z' }, { untilUtc: '2026-12-09T10:01:00Z' }])
    expect(() => incidentObservation({ ...page, ...invalid })).toThrow();
});

it('does not request installation incidents with only generic observability authority', async () => {
  const paths: string[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async request => {
    const path = new URL(String(request)).pathname;
    paths.push(path);
    return path === '/api/v1/session/capabilities' ? response(caps('installation.observability.read'))
      : response({ ready: true, observedAtUtc: asOf, measurement: null });
  });
  render(<Page login={session()}/>);
  await screen.findByText('Installation health');
  await waitFor(() => expect(paths).toEqual(['/api/v1/session/capabilities', '/api/v1/platform/observability']));
  expect(screen.queryByText('Installation incidents')).toBeNull();
});

it('refreshes the installation aggregate and clears it when the scope is withdrawn', async () => {
  let permitted = true;
  let snapshot: unknown = page;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (request, init) => {
    const path = new URL(String(request)).pathname;
    if (path === '/api/v1/session/capabilities') return response(permitted ? caps(incidentGrant) : caps());
    expect(path).toBe('/api/v1/platform/observability/incidents');
    expect(init?.method ?? 'GET').toBe('GET');
    expect(init?.body).toBeUndefined();
    return response(snapshot, permitted ? 200 : 403);
  });
  render(<Page login={session()}/>);
  await screen.findByText('Current evaluations');
  expect(screen.getByText(/active incidents/i).parentElement?.textContent).toMatch(/^active incidents0$/i);
  const refresh = () => fireEvent.click(screen.getByRole('button', { name: 'Refresh incidents' }));

  snapshot = { ...page, coverage: 'stale', suppression: 'withheld', series: series(null) };
  refresh();
  await screen.findByText('Installation incident evaluations are stale.');
  expect(screen.getByText(/active incidents/i).parentElement?.textContent).not.toMatch(/^active incidents0$/i);

  permitted = false;
  refresh();
  await waitFor(() => expect(screen.queryByText('Installation incidents')).toBeNull());
});
