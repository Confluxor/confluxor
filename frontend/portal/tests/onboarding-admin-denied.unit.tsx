// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';
import * as auth from '../src/auth';
import { createScope, DataScope } from '../src/session';
import { WorkspaceProviders } from '../src/pages/workspace-providers';

const ACTOR = '50000000-0000-0000-0000-000000000001';
const WORKSPACE = '50000000-0000-0000-0000-000000000002';
const INSTALL_REV = 'b'.repeat(64);
const IDENTITY_PATH = '/api/v1/local-identity';
const POLICY_PATH = `/api/v1/configuration/workspaces/${WORKSPACE}/providers/eligibility`;

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function nativeSession() {
  Object.defineProperty(window, 'webkit', {
    configurable: true,
    value: {
      messageHandlers: {
        confluxorAccount: {
          postMessage: vi.fn().mockResolvedValue({ accessToken: 'synthetic-owner-session', expiresIn: 600 }),
        },
      },
    },
  });
}

let dispose: (() => void) | undefined;
afterEach(() => {
  cleanup();
  dispose?.();
  dispose = undefined;
  Reflect.deleteProperty(window, 'webkit');
  vi.restoreAllMocks();
  history.replaceState(null, '', '/');
});

it('denies workspace admin view when membership says Administrator but /members returns 403', async () => {
  const calls: string[] = [];
  vi.spyOn(auth, 'isLocalIdentityOrigin').mockReturnValue(false);
  vi.spyOn(auth, 'signIn').mockResolvedValue({ secret: 'synthetic-session', expires: null, canReadIdentity: true });
  history.replaceState(null, '', `/console/admin/${WORKSPACE}/overview`);
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = new URL(String(input), location.origin).pathname;
    calls.push(path);
    if (path === '/api/v1/identity') return json({ principalId: ACTOR });
    if (path === `/api/v1/workspaces/${WORKSPACE}/membership`) {
      return json({ workspace: WORKSPACE, principal: ACTOR, role: 'Administrator', status: 'Active', revision: 1 });
    }
    if (path === `/api/v1/workspaces/${WORKSPACE}/members`) return json({}, 403);
    return json({}, 404);
  });

  render(<App/>);
  fireEvent.click(await screen.findByRole('button', { name: 'Sign in' }));
  expect(await screen.findByRole('heading', { name: 'Workspace administration denied' })).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'View provider policy' })).toBeNull();
  expect(calls.includes(POLICY_PATH)).toBe(false);
});

it('denies a non-admin member from admin routes without calling admin endpoints', async () => {
  const calls: string[] = [];
  vi.spyOn(auth, 'isLocalIdentityOrigin').mockReturnValue(false);
  vi.spyOn(auth, 'signIn').mockResolvedValue({ secret: 'synthetic-session', expires: null, canReadIdentity: true });
  history.replaceState(null, '', `/console/admin/${WORKSPACE}/overview`);
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = new URL(String(input), location.origin).pathname;
    calls.push(path);
    if (path === '/api/v1/identity') return json({ principalId: ACTOR });
    if (path === `/api/v1/workspaces/${WORKSPACE}/membership`) {
      return json({ workspace: WORKSPACE, principal: ACTOR, role: 'Engineer', status: 'Active', revision: 1 });
    }
    return json({}, 404);
  });

  render(<App/>);
  fireEvent.click(await screen.findByRole('button', { name: 'Sign in' }));
  expect(await screen.findByRole('heading', { name: 'Workspace administration denied' })).toBeTruthy();
  expect(calls.some(path => path.endsWith('/members'))).toBe(false);
  expect(calls.includes(POLICY_PATH)).toBe(false);
});

it('hides the provider restriction form after a save attempt is denied with 403', async () => {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  const writes: string[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === POLICY_PATH && (!init?.method || init.method === 'GET')) {
      return json({
        version: 1,
        workspace: WORKSPACE,
        revision: 0,
        installationRevision: INSTALL_REV,
        operation: null,
        allowedProviderRefs: null,
        eligibleProviderRefs: ['alpha', 'beta'],
        effectiveProviderRefs: ['alpha', 'beta'],
      });
    }
    if (path === POLICY_PATH && init?.method === 'POST') {
      writes.push(path);
      return json({}, 403);
    }
    return json({}, 404);
  });

  const life = new AbortController();
  const boundary = createScope('synthetic-token', WORKSPACE, () => undefined, life.signal);
  dispose = () => {
    life.abort();
    boundary.dispose();
  };
  render(<DataScope scope={boundary.scope}><WorkspaceProviders workspace={WORKSPACE}/></DataScope>);

  fireEvent.click(screen.getByRole('button', { name: 'View provider policy' }));
  fireEvent.click(await screen.findByRole('checkbox', { name: 'beta' }));
  fireEvent.click(screen.getByRole('button', { name: 'Save provider restriction' }));
  fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

  expect(await screen.findByRole('alert')).toBeTruthy();
  expect(writes).toHaveLength(1);
  expect(screen.queryByRole('button', { name: 'Save provider restriction' })).toBeNull();
  expect(screen.queryByRole('checkbox', { name: 'alpha' })).toBeNull();
});

it('keeps the project step incomplete when creating the first project is denied with 403', async () => {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  nativeSession();
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === IDENTITY_PATH) return json({ available: true, account: true });
    if (path === '/api/v1/identity') return json({ principalId: ACTOR });
    if (path === '/api/v1/session/workspaces') {
      return json({
        defaultPersonalWorkspace: WORKSPACE,
        entries: [{ id: WORKSPACE, relation: 'active', membershipRevision: 1, displayName: 'Personal' }],
        nextAfter: null,
        asOfUtc: '2026-12-28T00:00:00Z',
      });
    }
    if (path === `/api/v1/workspaces/${WORKSPACE}/membership`) {
      return json({ workspace: WORKSPACE, principal: ACTOR, role: 'Administrator', status: 'Active', revision: 1 });
    }
    if (path === `/api/v1/workspaces/${WORKSPACE}/projects` && (!init?.method || init.method === 'GET')) {
      return json({ projects: [], after: null, personalCreationAllowed: true });
    }
    if (path === `/api/v1/workspaces/${WORKSPACE}/projects` && init?.method === 'POST') {
      return json({}, 403);
    }
    return json({}, 404);
  });

  render(<App/>);
  fireEvent.change(await screen.findByRole('textbox', { name: 'Project name' }), { target: { value: 'Blocked project' } });
  fireEvent.click(screen.getByRole('button', { name: 'Create project' }));
  fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

  expect(await screen.findByRole('alert')).toBeTruthy();
  expect(screen.getByText('Project: Not created yet')).toBeTruthy();
  expect(screen.queryByText('Project: Done')).toBeNull();
  expect(screen.queryByText('Project Blocked project created.')).toBeNull();
});
