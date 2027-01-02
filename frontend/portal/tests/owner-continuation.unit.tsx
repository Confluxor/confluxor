import { act, cleanup, fireEvent, screen, waitFor } from '@testing-library/react';
import type { Root } from 'react-dom/client';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { registrationBinding } from './sign-in-fixture';

const mounted = vi.hoisted(() => ({ root: null as Root | null }));
vi.mock('react-dom/client', async importActual => {
  const client = await importActual<typeof import('react-dom/client')>();
  return { ...client, createRoot(element: Element) { mounted.root = client.createRoot(element); return mounted.root; } };
});

const id = (i: number) => '10000000-0000-0000-0000-' + String(i).padStart(12, '0');
const [owner, workspace, receipt, operation, grant] = [1, 2, 3, 4, 5].map(id) as [string, string, string, string, string];
const key = 'confluxor.portal.sign-in.v1';
const state = 's'.repeat(43);
const proof = 'synthetic-owner-proof';
const intent = { operation, displayName: 'Café', expectedRevision: 0, expectedOwner: owner };

beforeEach(() => { vi.resetModules(); sessionStorage.clear(); vi.spyOn(window, 'scrollTo').mockImplementation(() => undefined); });
afterEach(async () => {
  if (mounted.root) await act(async () => mounted.root?.unmount());
  mounted.root = null;
  cleanup(); document.body.replaceChildren(); sessionStorage.clear();
  history.replaceState(null, '', '/'); vi.restoreAllMocks();
});

async function returnFromIssuer(purpose: 'bootstrap' | 'exception', returnTo: string, ownerAction: object, api: (path: string, init?: RequestInit) => unknown) {
  const config = { issuer: 'https://issuer.test', discovery: 'https://issuer.test/meta', authorizationEndpoint: 'https://issuer.test/authorize',
    tokenEndpoint: 'https://issuer.test/token', redirectUri: location.origin + '/console/callback', clientId: 'fixture', resource: 'urn:owner',
    resourceParameter: 'resource', authenticationContext: 'owner', scope: purpose === 'bootstrap' ? 'installation:bootstrap' : 'governance:exception' };
  const requests: string[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input), location.origin);
    if (url.href === config.discovery) return Response.json({ issuer: config.issuer, authorization_endpoint: config.authorizationEndpoint,
      token_endpoint: config.tokenEndpoint, code_challenge_methods_supported: ['S256'] });
    if (url.href === config.tokenEndpoint) return Response.json({ token_type: 'bearer', access_token: proof, expires_in: 60 });
    if (url.pathname.endsWith('owner-registration')) return Response.json(config);
    if (!url.pathname.startsWith('/api/')) return new Response(null, { status: 404 });
    expect(new Headers(init?.headers).get('Authorization')).toBe('Bearer ' + proof);
    requests.push((init?.method ?? 'GET') + ' ' + url.pathname);
    return Response.json(api(url.pathname, init));
  });
  sessionStorage.setItem(key, JSON.stringify({ state, verifier: 'v'.repeat(43), registration: registrationBinding(config), purpose, returnTo, createdAt: Date.now(), ownerAction }));
  const mount = document.createElement('div');
  mount.id = 'root';
  document.body.appendChild(mount);
  history.replaceState(null, '', '/console/callback?code=fixture&state=' + state);
  await act(async () => { await import('../src/main'); });
  return requests;
}

it('finishes the submitted workspace creation after the owner redirect without an ordinary session', async () => {
  const requests = await returnFromIssuer('bootstrap', '/console/user', { purpose: 'bootstrap', principal: owner, create: true, intent }, (path, init) => {
    if (path.endsWith('/status')) return { state: 'unclaimed', revision: 0, owner };
    expect(JSON.parse(String(init?.body))).toEqual(intent);
    return { state: 'claimed', revision: 1, owner, workspace, receipt };
  });
  expect(await screen.findByText(receipt)).toBeTruthy();
  expect(requests).toEqual(['GET /api/v1/bootstrap/status', 'POST /api/v1/bootstrap/personal-workspace']);
  expect(sessionStorage.length).toBe(0);
  fireEvent.click(screen.getByRole('button', { name: 'Open personal workspace' }));
  await waitFor(() => expect(location.pathname).toBe('/console/user/' + workspace + '/overview'));
  expect(screen.queryByText(receipt)).toBeNull();
});

it('refuses to continue when the owner is not the account that asked', async () => {
  const requests = await returnFromIssuer('bootstrap', '/console/user', { purpose: 'bootstrap', principal: owner, create: true, intent },
    () => ({ state: 'unclaimed', revision: 0, owner: workspace }));
  expect((await screen.findByRole('alert')).textContent).toContain('same account');
  expect(requests).toEqual(['GET /api/v1/bootstrap/status']);
});

it('shows the requested exception history and withdraws it when the page is left', async () => {
  const requests = await returnFromIssuer('exception', '/console/user/' + workspace + '/overview', { purpose: 'exception', workspace, grant },
    () => ({ workspace, grant, rows: [], source: 'retained-exception-decisions', nextAfter: null }));
  expect(await screen.findByText('No remaining decisions for this grant.')).toBeTruthy();
  expect(requests).toEqual(['GET /api/v1/workspaces/' + workspace + '/governance/exception-history/' + grant]);
  expect(sessionStorage.length).toBe(0);
  act(() => { window.dispatchEvent(new Event('pagehide')); });
  expect(screen.queryByText('No remaining decisions for this grant.')).toBeNull();
  expect(screen.getByRole('button', { name: 'Sign in' })).toBeTruthy();
});

it('continues to the requested later decisions after the owner redirect', async () => {
  const after = '639009648020000000.0.10000000000000000000000000000003.5';
  await returnFromIssuer('exception', '/console/user/' + workspace + '/overview', { purpose: 'exception', workspace, grant, after },
    () => ({ workspace, grant, rows: [], source: 'retained-exception-decisions', nextAfter: null }));
  expect(await screen.findByText('No remaining decisions for this grant.')).toBeTruthy();
  expect((screen.getByLabelText('Exception grant ID') as HTMLInputElement).value).toBe(grant);
  const reads = vi.mocked(fetch).mock.calls.map(([input]) => new URL(String(input), location.origin)).filter(url => url.pathname.includes('/exception-history/'));
  expect(reads.map(url => url.searchParams.get('after'))).toEqual([after]);
});
