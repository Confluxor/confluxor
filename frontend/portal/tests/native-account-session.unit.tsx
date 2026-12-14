// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';

const identity = '/api/v1/local-identity';
const actor = '10000000-0000-0000-0000-000000000001';
const workspace = '10000000-0000-0000-0000-000000000002';
const bearer = 'synthetic-account-bearer';

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(window, 'webkit');
  vi.restoreAllMocks();
  history.replaceState(null, '', '/');
});

it('connects automatically through the native bridge and exposes the ordinary engineering workspace', async () => {
  const postMessage = vi.fn(async () => ({ accessToken: bearer, expiresIn: 600 }));
  Object.defineProperty(window, 'webkit', {
    configurable: true, value: { messageHandlers: { confluxorAccount: { postMessage } } },
  });
  const popup = vi.spyOn(window, 'open').mockReturnValue(null);
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === identity && init?.method !== 'DELETE') {
      expect(init?.method).toBeUndefined();
      return Response.json({ available: true, account: true });
    }
    if (path === identity) return new Response(null, { status: 204 });
    expect(new Headers(init?.headers).get('Authorization')).toBe('Bearer ' + bearer);
    if (path === '/api/v1/identity') return Response.json({ principalId: actor });
    if (path === '/api/v1/session/workspaces') return Response.json({
      defaultPersonalWorkspace: workspace,
      entries: [{ id: workspace, relation: 'active', membershipRevision: 1, displayName: 'Personal workspace' }],
      nextAfter: null, asOfUtc: '2026-12-12T00:00:00Z',
    });
    if (path === `/api/v1/workspaces/${workspace}/membership`)
      return Response.json({ workspace, principal: actor, role: 'Administrator', status: 'Active', revision: 1 });
    if (path === identity + '/engineering') return Response.json({ available: true });
    return new Response(null, { status: 404 });
  });
  render(<App/>);
  expect(await screen.findByRole('button', { name: 'Open engineering workspace' })).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Sign in' })).toBeNull();
  expect(postMessage).toHaveBeenCalledExactlyOnceWith('session');
  expect(fetch.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false);
  expect(popup).not.toHaveBeenCalled();
});

it('requires the native bridge when a regular browser reaches an account-backed listener', async () => {
  const fetch = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json({ available: true, account: true }));
  render(<App/>);
  expect(await screen.findByText(/Open the personal portal from Local Setup/)).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Sign in' })).toBeNull();
  expect(fetch).toHaveBeenCalledTimes(1);
});
