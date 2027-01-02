import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { InstallationAdministration, useInstallation } from '../src/pages/installation';
import { trustGrant, trustPage } from '../src/pages/installation-trust';

const principal = '10000000-0000-4000-8000-000000000001';
const at = '2026-12-09T10:00:00.1234567+00:00';
const policy = { version: 1, transportRequirement: 'Classical', signatureRequirement: 'Classical' };
const transport = { source: 'worker-listener', workerTlsVersion: 'TLS 1.3',
  keyEstablishmentEvidence: 'VerifiedClassical', policyAssessment: 'MeetsPolicy' };
const access = { state: 'current', observedAtUtc: at, http401: '0', http403: '9223372036854775807' };
const noSample = { state: 'unavailable', observedAtUtc: null, http401: null, http403: null };
const page = { version: 1, policy, transport, access, requestTokenSignatureAssessment: 'MeetsPolicy' };
const caps = (...operations: string[]) => ({ principal, identityKind: 'user', authorizationVersion: 1,
  workspace: null, installationGrants: operations.map(operation => ({ operation, scope: 'installation', revision: 'a'.repeat(64) })) });
const session = () => ({ canReadIdentity: true, principal, secret: 'fixture', life: new AbortController() });
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
const refresh = () => fireEvent.click(screen.getByRole('button', { name: 'Refresh trust evidence' }));

function Page({ login }: { login: ReturnType<typeof session> }) {
  const authority = useInstallation(login);
  return authority && <InstallationAdministration access={authority}/>;
}

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('retains exact counters and separates policy, request transport and unavailable observations', () => {
  const decoded = trustPage({ ...page, principal, transport: { ...transport, peer: 'private-peer', sni: 'private-name' } });
  expect(decoded).toEqual({ policy, transport: { source: 'worker-listener',
    workerTlsVersion: 'TLS 1.3', keyEstablishmentEvidence: 'VerifiedClassical' }, access });
  const hybrid = trustPage({ ...page, policy: { ...policy, transportRequirement: 'HybridRequired' },
    transport: { ...transport, source: 'authenticated-ingress', keyEstablishmentEvidence: 'VerifiedHybrid' },
    access: { ...noSample, state: 'awaiting-sample' } });
  expect(hybrid.transport).toEqual({ source: 'authenticated-ingress', workerTlsVersion: 'TLS 1.3', keyEstablishmentEvidence: 'VerifiedHybrid' });
  expect(hybrid.access).toEqual({ ...noSample, state: 'awaiting-sample' });
  const partial = trustPage({ ...page, policy: { ...policy, transportRequirement: 'PostQuantumRequired' },
    transport: { ...transport, source: 'unavailable', workerTlsVersion: null, keyEstablishmentEvidence: null },
    access: noSample });
  expect(partial.transport.workerTlsVersion).toBeNull();
  expect(partial.access.http401).toBeNull();
});

it('rejects incoherent trust evidence without inventing protocols, time or counts', () => {
  const invalid = [
    { version: 2 }, { requestTokenSignatureAssessment: 'Unverified' }, { policy: { ...policy, version: 2 } },
    { policy: { ...policy, signatureRequirement: 'unknown' } },
    ...['HybridRequired', 'PostQuantumRequired'].map(transportRequirement => ({ policy: { ...policy, transportRequirement } })),
    ...[{ policyAssessment: 'Degraded' }, { workerTlsVersion: 'TLS 1.1' }, { source: 'untrusted' }, { source: 'unavailable' },
      { keyEstablishmentEvidence: 'Unverified' }, { keyEstablishmentEvidence: 'VerifiedHybrid' },
      { source: 'authenticated-ingress' }, { source: 'authenticated-ingress', keyEstablishmentEvidence: 'VerifiedHybrid', workerTlsVersion: 'TLS 1.2' },
      { source: 'unavailable', keyEstablishmentEvidence: null }, { workerTlsVersion: null }].map(fields => ({ transport: { ...transport, ...fields } })),
    ...[{ state: 'missing' }, { http401: -1 }, { http401: '00' }, { http403: '9223372036854775808' },
      { observedAtUtc: null }, { observedAtUtc: '2026-12-09T00:00:00+01:00' },
      { observedAtUtc: '2026-13-09T00:00:00Z' }].map(fields => ({ access: { ...access, ...fields } })),
    ...[{ observedAtUtc: at }, { http401: '0' }, { http403: '0' }]
      .map(fields => ({ access: { ...noSample, ...fields } })),
  ];
  for (const change of invalid) expect(() => trustPage({ ...page, ...change })).toThrow();
});

it('shows the authenticated read only when the independently held trust grant is current', async () => {
  const paths: string[] = [];
  let granted = false;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async request => {
    const path = new URL(String(request)).pathname;
    paths.push(path);
    if (path === '/api/v1/session/capabilities')
      return response(granted ? caps(trustGrant) : caps('installation.observability.read'));
    if (path === '/api/v1/platform/observability') return response({ ready: true, observedAtUtc: at, measurement: null });
    expect(path).toBe('/api/v1/platform/trust');
    return response(page, granted ? 200 : 403);
  });
  render(<Page login={session()}/>);
  await screen.findByText('Installation health');
  await waitFor(() => expect(paths).toEqual(['/api/v1/session/capabilities', '/api/v1/platform/observability']));
  expect(screen.queryByText('Installation trust')).toBeNull();

  granted = true;
  fireEvent.focus(window);
  await screen.findByText('Installed identity policy');
  expect(screen.getByText('This request')).toBeTruthy();
  granted = false;
  refresh();
  await waitFor(() => expect(screen.queryByText('Installation trust')).toBeNull());
  expect(paths).not.toContain('/health/identity-crypto');
  expect(paths).not.toContain('/api/v1/observability/operations');
});

it('keeps optional sampling visible with exact counts and clears data after an unavailable response', async () => {
  let selection: { policy: typeof policy; transport: { source: string; workerTlsVersion: string | null;
    keyEstablishmentEvidence: string | null; policyAssessment: string }; access: typeof access | typeof noSample;
    version: number; requestTokenSignatureAssessment: string } = { ...page, access: { ...noSample, state: 'awaiting-sample' } };
  let status = 200;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (request, init) => {
    const path = new URL(String(request)).pathname;
    if (path === '/api/v1/session/capabilities') return response(caps(trustGrant));
    expect(path).toBe('/api/v1/platform/trust');
    expect(init?.method ?? 'GET').toBe('GET');
    expect(init?.body).toBeUndefined();
    return response(selection, status);
  });
  render(<Page login={session()}/>);
  await screen.findByText('Waiting for the first retained access sample.');
  expect(screen.queryByText('HTTP 401')).toBeNull();
  selection = { ...page, access: noSample,
    transport: { ...transport, source: 'unavailable', workerTlsVersion: null, keyEstablishmentEvidence: null } };
  refresh();
  await screen.findByText('Runtime sampling is unavailable for this installation.');

  selection = { ...page, access: { ...access, state: 'stale' } };
  refresh();
  await screen.findByText(/Sample stale/);
  expect(screen.getByText('HTTP 401').nextElementSibling?.textContent).toBe('0');
  expect(screen.getByText('HTTP 403').nextElementSibling?.textContent).toBe(access.http403);

  status = 503;
  refresh();
  await screen.findByRole('alert');
  expect(screen.queryByText('HTTP 401')).toBeNull();
  expect(screen.queryByText('Installed identity policy')).toBeNull();
});
