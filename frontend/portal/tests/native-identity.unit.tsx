// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';
import { localIdentityAvailable, ownerRegistrationAvailable, signIn } from '../src/auth';

const endpoint = '/api/v1/local-identity';
const secret = 'synthetic-local-bearer';
const response = (body: object, status = 200) => Response.json(body, { status });
const fixtureSignal = () => new AbortController().signal;

afterEach(() => { cleanup(); vi.restoreAllMocks(); history.replaceState(null, '', '/'); });

it('checks the local profile before the ordinary sign-in and withdraws credentials on sign-out', async () => {
  const popup = vi.spyOn(window, 'open').mockReturnValue(null);
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === endpoint) {
      if (init?.method === 'DELETE') {
        expect(new Headers(init.headers).get('Authorization')).toBe('Bearer ' + secret);
        return new Response(null, { status: 204 });
      }
      if (init?.method === 'POST') {
        expect(JSON.parse(String(init.body))).toEqual({ purpose: 'session' });
        return response({ accessToken: secret, expiresIn: 600 });
      }
      return response({ available: true });
    }
    if (path === '/api/v1/identity')
      return response({ principalId: '10000000-0000-0000-0000-000000000001' });
    return response({}, 404);
  });

  render(<App/>);
  const button = await screen.findByRole('button', { name: 'Sign in' });
  await waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
  fireEvent.click(button);
  fireEvent.click(await screen.findByRole('button', { name: 'Sign out' }));
  await waitFor(() => expect(fetch.mock.calls.filter(([, init]) => init?.method === 'DELETE')).toHaveLength(1));
  expect(popup).not.toHaveBeenCalled();
});

it('creates a personal workspace with just a name, then reopens it without engineering scopes', async () => {
  const actor = '10000000-0000-0000-0000-000000000001';
  const workspace = '10000000-0000-0000-0000-000000000002';
  const receipt = '10000000-0000-0000-0000-000000000003';
  const purposes: string[] = [];
  const authenticatedPaths: string[] = [];
  let created = false;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    const token = new Headers(init?.headers).get('Authorization');
    if (path === endpoint) {
      if (init?.method === 'DELETE') return new Response(null, { status: 204 });
      if (init?.method !== 'POST') return response({ available: true });
      const { purpose } = JSON.parse(String(init.body));
      purposes.push(purpose);
      return response({ accessToken: purpose === 'session' ? secret : 'synthetic-owner-proof', expiresIn: purpose === 'session' ? 600 : 60 });
    }
    authenticatedPaths.push(path);
    if (path.startsWith('/api/v1/bootstrap/')) {
      expect(token).toBe('Bearer synthetic-owner-proof');
      if (path.endsWith('/status')) return response({ owner: actor, revision: 0, state: 'unclaimed' });
      expect(init?.method).toBe('POST');
      expect(JSON.parse(String(init?.body))).toEqual({
        operation: expect.stringMatching(/^[\da-f-]{36}$/), expectedOwner: actor, expectedRevision: 0, displayName: 'Personal workspace',
      });
      created = true;
      return response({ owner: actor, workspace, receipt, revision: 1, state: 'claimed' });
    }
    expect(token).toBe('Bearer ' + secret);
    if (path === '/api/v1/identity') return response({ principalId: actor });
    if (path === '/api/v1/session/workspaces') return response({
      defaultPersonalWorkspace: created ? workspace : null,
      entries: created ? [{ id: workspace, relation: 'active', membershipRevision: 1, displayName: 'Personal workspace' }] : [],
      nextAfter: null, asOfUtc: '2026-12-11T12:00:00Z',
    });
    if (path === `/api/v1/workspaces/${workspace}/membership`)
      return response({ workspace, principal: actor, role: 'Administrator', status: 'Active', revision: 1 });
    return response({}, 401);
  });
  async function signInFromPortal() {
    const button = await screen.findByRole('button', { name: 'Sign in' });
    await waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(button);
  }
  history.replaceState(null, '', '/console/admin');
  render(<App />);
  await signInFromPortal();
  expect((await screen.findByRole('textbox', { name: 'Workspace name' }) as HTMLInputElement).value).toBe('Personal workspace');
  expect(screen.queryByLabelText('Workspace ID')).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'Create personal workspace' }));
  await screen.findByRole('heading', { name: /^Personal workspace$/ });
  expect(screen.getByText(/No provider or funding is configured/)).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Sign out' }));
  await signInFromPortal();
  await screen.findByRole('heading', { name: /^Personal workspace$/ });
  expect(screen.queryByRole('textbox')).toBeNull();
  expect(purposes).toEqual(['session', 'bootstrap', 'session']);
  expect(authenticatedPaths).not.toContain(`/api/v1/workspaces/${workspace}/runs`);
  expect(authenticatedPaths).not.toContain('/api/v1/session/capabilities');
});

it.each([401, 429, 503])('explains native authentication failure %s without discarding the retry', async status => {
  vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(response({ available: true }))
    .mockResolvedValueOnce(response({}, status));
  render(<App />);
  const button = await screen.findByRole('button', { name: 'Sign in' });
  await waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
  fireEvent.click(button);
  const message = status === 401 ? 'The Mac did not approve' : status === 429 ? 'Another Mac authentication' : 'Confluxor could not verify';
  expect(await screen.findByText(new RegExp(message))).toBeTruthy();
  expect((button as HTMLButtonElement).disabled).toBe(false);
});

it('retries a failed local profile and leaves portal sign-in available on explicit absence', async () => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(response({}, 503)).mockResolvedValueOnce(response({}, 404));
  const remote = vi.spyOn(await import('../src/auth'), 'signIn').mockResolvedValue(null);
  render(<App/>);
  fireEvent.click(await screen.findByRole('button', { name: 'Retry identity check' }));
  const button = await screen.findByRole('button', { name: 'Sign in' });
  await waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
  fireEvent.click(button);
  await waitFor(() => expect(remote).toHaveBeenCalledWith(expect.any(AbortSignal),'session',false));
});

it.each(['bootstrap', 'exception'] as const)('gets a fresh %s credential and withdraws it idempotently', async purpose => {
  const fetch = vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(response({ available: true }))
    .mockResolvedValueOnce(response({ accessToken: secret, expiresIn: 60 }))
    .mockResolvedValueOnce(new Response(null, { status: 204 }));
  expect(await ownerRegistrationAvailable(fixtureSignal(), purpose)).toBe(true);
  const proof = await signIn(fixtureSignal(), purpose, true);
  expect(proof).not.toBeNull();
  if (!proof) throw new Error('Expected a local credential.');
  expect(proof).toMatchObject({ secret, canReadIdentity: false });
  expect(fetch.mock.calls[1]?.[0]).toBe(endpoint);
  expect(JSON.parse(String(fetch.mock.calls[1]?.[1]?.body))).toEqual({ purpose });
  await proof.revoke?.();
  await proof.revoke?.();
  expect(fetch).toHaveBeenCalledTimes(3);
});

it.each([{}, { available: false }, { available: true, issuer: 'untrusted' }])('fails closed for malformed profiles %#', async payload => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(response(payload));
  await expect(localIdentityAvailable(fixtureSignal())).rejects.toThrow('profile');
});

it.each([0, 61, '60', null])('rejects invalid native owner expiry %#', async expiresIn => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(response({ accessToken: secret, expiresIn }));
  await expect(signIn(fixtureSignal(), 'exception', true)).rejects.toThrow('invalid sign-in response');
});
