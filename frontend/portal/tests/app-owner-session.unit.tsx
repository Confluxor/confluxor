// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';
import { callback, takeCompletedSignIn } from '../src/auth';
import { registrationBinding } from './sign-in-fixture';

const identity = '/api/v1/local-identity';
const actor = '30000000-0000-0000-0000-000000000001';
const workspace = '30000000-0000-0000-0000-000000000002';
const session = 'synthetic-owner-session';
const name = 'Owner session fixture';

function bridge(acquire: ReturnType<typeof vi.fn>) {
  Object.defineProperty(window, 'webkit', {
    configurable: true,
    value: { messageHandlers: { confluxorAccount: { postMessage: acquire } } },
  });
}

function localTransport(engineering: () => Response) {
  const revoked: (string | null)[] = [];
  const principalReads: (string | null)[] = [];
  const requests: string[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    const credential = new Headers(init?.headers).get('Authorization');
    requests.push(path);
    if (path === identity && init?.method === 'DELETE') {
      revoked.push(credential);
      return new Response(null, { status: 204 });
    }
    if (path === identity) return Response.json({ available: true, account: true });
    if (path === '/api/v1/identity') {
      principalReads.push(credential);
      return Response.json({ principalId: actor });
    }
    if (path === '/api/v1/session/workspaces') return Response.json({
      defaultPersonalWorkspace: workspace,
      entries: [{ id: workspace, relation: 'active', membershipRevision: 1, displayName: name }],
      nextAfter: null, asOfUtc: '2026-12-14T00:00:00Z',
    });
    if (path === `/api/v1/workspaces/${workspace}/membership`)
      return Response.json({ workspace, principal: actor, role: 'Administrator', status: 'Active', revision: 1 });
    if (path === identity + '/engineering') return engineering();
    return new Response(null, { status: 404 });
  });
  return { revoked, principalReads, requests };
}

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(window, 'webkit');
  vi.restoreAllMocks();
  history.replaceState(null, '', '/');
});

it('retries a failed account bridge without exposing its error or falling back to interactive sign-in', async () => {
  const acquire = vi.fn()
    .mockRejectedValueOnce(new Error('private-native-details'))
    .mockResolvedValueOnce({ accessToken: session, expiresIn: 600 });
  bridge(acquire);
  const open = vi.spyOn(window, 'open').mockReturnValue(null);
  const { principalReads, requests } = localTransport(() => Response.json({ available: true }));

  render(<App/>);
  expect(await screen.findByText(/The personal session is unavailable/)).toBeTruthy();
  expect(screen.queryByText(/private-native-details/)).toBeNull();
  expect(requests).toEqual([identity]);
  fireEvent.click(screen.getByRole('button', { name: 'Retry connection' }));
  expect(await screen.findByRole('heading', { name })).toBeTruthy();
  expect(acquire.mock.calls).toEqual([['session'], ['session']]);
  expect(principalReads).toEqual(['Bearer ' + session]);
  expect(open).not.toHaveBeenCalled();
  expect(screen.queryByRole('button', { name: 'Sign in' })).toBeNull();
});

it('offers a bounded setup path for a missing engineering endpoint and keeps history opt-in', async () => {
  bridge(vi.fn().mockResolvedValue({ accessToken: session, expiresIn: 600 }));
  const { requests } = localTransport(() => new Response(null, { status: 404 }));

  render(<App/>);
  expect(await screen.findByText(/use Local Setup with a pinned catalog/)).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Open engineering workspace' })).toBeNull();
  expect(screen.queryByRole('textbox', { name: 'Exception grant ID' })).toBeNull();
  const show = screen.getByRole('button', { name: 'Review restricted history' });
  expect(show.getAttribute('aria-expanded')).toBe('false');
  fireEvent.click(show);
  expect(await screen.findByRole('textbox', { name: 'Exception grant ID' })).toBeTruthy();
  expect(requests.some(path => path.includes('/governance/exception-history'))).toBe(false);
  const hide = screen.getByRole('button', { name: 'Hide restricted history' });
  expect(hide.getAttribute('aria-expanded')).toBe('true');
  fireEvent.click(hide);
  expect(screen.queryByRole('textbox', { name: 'Exception grant ID' })).toBeNull();
});

it('withdraws the expired account credential before reading with its replacement', async () => {
  const replacement = 'synthetic-owner-replacement';
  const acquire = vi.fn()
    .mockResolvedValueOnce({ accessToken: session, expiresIn: 1 })
    .mockResolvedValueOnce({ accessToken: replacement, expiresIn: 600 });
  bridge(acquire);
  const { revoked, principalReads } = localTransport(() => Response.json({ available: true }));

  render(<App/>);
  expect(await screen.findByRole('heading', { name })).toBeTruthy();
  await waitFor(() => expect(principalReads).toEqual(['Bearer ' + session, 'Bearer ' + replacement]), { timeout: 2500 });
  expect(revoked).toEqual(['Bearer ' + session]);
  expect(acquire.mock.calls).toEqual([['session'], ['session']]);
  expect(screen.queryByRole('button', { name: 'Sign in' })).toBeNull();
});

it('keeps a completed provider sign-in until the loopback portal knows it has no local identity', async () => {
  const issuer = 'https://issuer.test';
  const config = { issuer, discovery: issuer + '/meta', authorizationEndpoint: issuer + '/authorize', tokenEndpoint: issuer + '/token',
    redirectUri: location.origin + '/console/callback', clientId: 'fixture', resource: 'urn:console', resourceParameter: 'resource',
    scope: 'identity:read workspace:read' };
  let answerProfile!: (response: Response) => void;
  const profile = new Promise<Response>(resolve => { answerProfile = resolve; });
  const principalReads: (string | null)[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input), location.origin);
    if (url.href === config.discovery) return Response.json({ issuer, authorization_endpoint: config.authorizationEndpoint,
      token_endpoint: config.tokenEndpoint, code_challenge_methods_supported: ['S256'] });
    if (url.href === config.tokenEndpoint) return Response.json({ token_type: 'bearer', access_token: session, expires_in: 600 });
    if (url.pathname === '/console/registration') return Response.json(config);
    if (url.pathname === identity) return profile;
    if (url.pathname === '/api/v1/identity') {
      principalReads.push(new Headers(init?.headers).get('Authorization'));
      return Response.json({ principalId: actor });
    }
    return new Response(null, { status: 404 });
  });
  const state = 's'.repeat(43);
  sessionStorage.setItem('confluxor.portal.sign-in.v1', JSON.stringify({ state, verifier: 'v'.repeat(43), registration: registrationBinding(config), purpose: 'session',
    returnTo: '/console/user', createdAt: Date.now() }));
  history.replaceState(null, '', '/console/callback?code=fixture&state=' + state);
  await expect(callback()).resolves.toMatchObject({ ok: true });
  history.replaceState(null, '', '/console/user');

  render(<App/>);
  expect(screen.getByRole('button', { name: 'Sign in' })).toBeTruthy();
  expect(principalReads).toEqual([]);
  answerProfile(new Response(null, { status: 404 }));
  expect(await screen.findByRole('heading', { name: 'Choose a workspace' })).toBeTruthy();
  expect(principalReads).toEqual(['Bearer ' + session]);
  expect(screen.queryByRole('button', { name: 'Sign in' })).toBeNull();
});

it('discards an unused owner proof on sign-out', async () => {
  const issuer = 'https://issuer.test';
  const config = { issuer, discovery: issuer + '/meta', authorizationEndpoint: issuer + '/authorize', tokenEndpoint: issuer + '/token',
    redirectUri: location.origin + '/console/callback', clientId: 'fixture', resource: 'urn:console', resourceParameter: 'resource' };
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const url = new URL(String(input), location.origin);
    if (url.href === config.discovery) return Response.json({ issuer, authorization_endpoint: config.authorizationEndpoint,
      token_endpoint: config.tokenEndpoint, code_challenge_methods_supported: ['S256'] });
    if (url.href === config.tokenEndpoint) return Response.json({ token_type: 'bearer', access_token: session, expires_in: 600 });
    if (url.pathname === '/console/registration') return Response.json({ ...config, scope: 'identity:read workspace:read' });
    if (url.pathname === '/console/owner-registration')
      return Response.json({ ...config, scope: 'installation:bootstrap', authenticationContext: 'owner' });
    if (url.pathname === '/api/v1/identity') return Response.json({ principalId: actor });
    return new Response(null, { status: 404 });
  });
  const state = 's'.repeat(43);
  for (const transaction of [{ purpose: 'session', registration: registrationBinding({ ...config, scope: 'identity:read workspace:read' }) },
    { purpose: 'bootstrap', registration: registrationBinding({ ...config, scope: 'installation:bootstrap', authenticationContext: 'owner' }), ownerAction: { purpose: 'bootstrap', principal: actor, create: false } }]) {
    sessionStorage.setItem('confluxor.portal.sign-in.v1', JSON.stringify({ state, verifier: 'v'.repeat(43),
      returnTo: '/console/user', createdAt: Date.now(), ...transaction }));
    history.replaceState(null, '', '/console/callback?code=fixture&state=' + state);
    await expect(callback()).resolves.toMatchObject({ ok: true });
  }
  history.replaceState(null, '', '/console/user');

  render(<App/>);
  fireEvent.click(await screen.findByRole('button', { name: 'Sign out' }));
  expect(await screen.findByRole('button', { name: 'Sign in' })).toBeTruthy();
  expect(takeCompletedSignIn('bootstrap')).toBeUndefined();
});
