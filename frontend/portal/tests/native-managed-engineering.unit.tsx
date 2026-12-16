// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';

const actor = '10000000-0000-0000-0000-000000000001';
const workspace = '10000000-0000-0000-0000-000000000002';
const bearer = 'synthetic-managed-owner';

function managedAccount({ installation = true, administrator = true } = {}) {
  Object.defineProperty(window, 'webkit', {
    configurable: true, value: { messageHandlers: { confluxorAccount: {
      postMessage: vi.fn(async () => ({ accessToken: bearer, expiresIn: 600 })),
    } } },
  });
  return vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === '/api/v1/local-identity') return init?.method === 'DELETE'
      ? new Response(null, { status: 204 })
      : Response.json({ available: true, account: true });
    expect(new Headers(init?.headers).get('Authorization')).toBe('Bearer ' + bearer);
    if (path === '/api/v1/identity') return Response.json({ principalId: actor });
    if (path === '/api/v1/session/capabilities') return Response.json({
      principal: actor, identityKind: 'user', authorizationVersion: 1, workspace: null,
      installationGrants: installation
        ? [{ operation: 'installation.configuration.read', scope: 'installation', revision: 'a'.repeat(64) }]
        : [],
    });
    if (path === '/api/v1/session/workspaces') return Response.json({
      defaultPersonalWorkspace: workspace,
      entries: [{ id: workspace, relation: 'active', membershipRevision: 1, displayName: 'Personal workspace' }],
      nextAfter: null, asOfUtc: '2026-12-12T00:00:00Z',
    });
    if (path === '/api/v1/local-identity/engineering') return Response.json({ available: true });
    if (path === `/api/v1/workspaces/${workspace}/membership`) return Response.json({
      workspace, principal: actor, role: administrator ? 'Administrator' : 'Engineer', status: 'Active', revision: 1,
    });
    if (path === `/api/v1/workspaces/${workspace}/members`) return Response.json([]);
    return new Response(null, { status: 404 });
  });
}

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(window, 'webkit');
  vi.restoreAllMocks();
  history.replaceState(null, '', '/');
});

it('opens managed workspace administration and returns to the same engineering workspace', async () => {
  managedAccount();
  render(<App/>);
  fireEvent.click(await screen.findByRole('button', { name: 'Open engineering workspace' }));
  fireEvent.click(await screen.findByRole('link', { name: 'Admin mode' }));
  expect(location.pathname).toBe(`/console/admin/${workspace}/overview`);
  fireEvent.click(await screen.findByRole('link', { name: 'Installation administration' }));
  expect(location.pathname).toBe('/console/admin');
  fireEvent.click(await screen.findByRole('link', { name: 'Engineering workspace' }));
  expect(location.pathname).toBe(`/console/user/${workspace}/overview`);
});

it.each([{ installation: false }, { administrator: false }])(
  'keeps workspace administration gated when either authority is absent %#',
  async (authority) => {
    const fetch = managedAccount(authority);
    render(<App/>);
    fireEvent.click(await screen.findByRole('button', { name: 'Open engineering workspace' }));
    await screen.findByRole('link', { name: 'Personal workspace' });
    expect(screen.queryByRole('link', { name: 'Admin mode' })).toBeNull();
    if (authority.installation === false) {
      expect(screen.queryByRole('link', { name: 'Installation administration' })).toBeNull();
    } else {
      await screen.findByRole('link', { name: 'Installation administration' });
    }
    expect(fetch.mock.calls.some(([input]) => String(input).includes('/members?'))).toBe(false);
  },
);
