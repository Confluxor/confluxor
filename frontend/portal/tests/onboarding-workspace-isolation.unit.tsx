// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';
import * as auth from '../src/auth';
import { providerReceipt, workspaceProviderPolicy } from '../src/pages/workspace-providers';
import { readWorkspaceSettings } from '../src/pages/workspace-directory';
import { providerEvidence } from '../src/pages/personal-provider-evidence';

const ACTOR = '60000000-0000-0000-0000-000000000001';
const WS_A = '60000000-0000-0000-0000-00000000000a';
const WS_B = '60000000-0000-0000-0000-00000000000b';
const TASK_A = '60000000-0000-0000-0000-00000000001a';
const TASK_B = '60000000-0000-0000-0000-00000000001b';
const RUN_A = '60000000-0000-0000-0000-00000000002a';
const RUN_B = '60000000-0000-0000-0000-00000000002b';
const OP = '60000000-0000-0000-0000-000000000030';
const INSTALL_REV = 'c'.repeat(64);
const IDENTITY_PATH = '/api/v1/local-identity';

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

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(window, 'webkit');
  vi.restoreAllMocks();
  history.replaceState(null, '', '/');
});

it('rejects provider eligibility policy belonging to another workspace', () => {
  expect(() => workspaceProviderPolicy({
    version: 1,
    workspace: WS_B,
    revision: 0,
    installationRevision: INSTALL_REV,
    operation: null,
    allowedProviderRefs: null,
    eligibleProviderRefs: ['alpha'],
    effectiveProviderRefs: ['alpha'],
  }, WS_A)).toThrow();
});

it('rejects provider eligibility receipt belonging to another workspace', () => {
  expect(() => providerReceipt({
    version: 1,
    workspace: WS_B,
    operation: OP,
    revision: 1,
    installationRevision: INSTALL_REV,
    allowedProviderRefs: ['alpha'],
  }, WS_A, {
    version: 1,
    operation: OP,
    expectedRevision: 0,
    expectedInstallationRevision: INSTALL_REV,
    allowedProviderRefs: ['alpha'],
  })).toThrow();
});

it('rejects workspace settings belonging to another workspace', () => {
  expect(() => readWorkspaceSettings({
    workspace: WS_B,
    ownership: 'bootstrap',
    revision: 1,
    displayName: 'Foreign Workspace',
  }, WS_A)).toThrow();
});

it('rejects provider evidence belonging to another workspace, task, or run', () => {
  const base = {
    workspace: WS_A,
    task: TASK_A,
    run: RUN_A,
    watermark: '2026-12-28T00:00:00Z',
    nextAfter: null,
    coverage: 'operational-window-personal-run-provider-evidence',
    suppression: 'unattributed-and-other-recipients-excluded',
    rows: [],
  };

  expect(() => providerEvidence({ ...base, workspace: WS_B }, WS_A, TASK_A, RUN_A)).toThrow();
  expect(() => providerEvidence({ ...base, task: TASK_B }, WS_A, TASK_A, RUN_A)).toThrow();
  expect(() => providerEvidence({ ...base, run: RUN_B }, WS_A, TASK_A, RUN_A)).toThrow();
});

it('refuses local personal workspace setup when membership responds for another workspace', async () => {
  nativeSession();
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === IDENTITY_PATH) return json({ available: true, account: true });
    if (path === '/api/v1/identity') return json({ principalId: ACTOR });
    if (path === '/api/v1/session/workspaces') {
      return json({
        defaultPersonalWorkspace: WS_A,
        entries: [{ id: WS_A, relation: 'active', membershipRevision: 1, displayName: 'Workspace A' }],
        nextAfter: null,
        asOfUtc: '2026-12-28T00:00:00Z',
      });
    }
    if (path === `/api/v1/workspaces/${WS_A}/membership`) {
      return json({ workspace: WS_B, principal: ACTOR, role: 'Administrator', status: 'Active', revision: 1 });
    }
    return json({}, 404);
  });

  render(<App/>);
  expect(await screen.findByRole('heading', { name: 'Personal workspace unavailable' })).toBeTruthy();
  expect(screen.queryByRole('list', { name: 'Setup progress' })).toBeNull();
  expect(screen.queryByText('Workspace A')).toBeNull();
});

it('blocks access to another workspace route when membership is denied', async () => {
  vi.spyOn(auth, 'isLocalIdentityOrigin').mockReturnValue(false);
  vi.spyOn(auth, 'signIn').mockResolvedValue({ secret: 'synthetic-session', expires: null, canReadIdentity: true });
  history.replaceState(null, '', `/console/user/${WS_B}/tasks`);
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === '/api/v1/identity') return json({ principalId: ACTOR });
    if (path === '/api/v1/session/workspaces') {
      return json({
        defaultPersonalWorkspace: WS_A,
        entries: [{ id: WS_A, relation: 'active', membershipRevision: 1, displayName: 'Workspace A' }],
        nextAfter: null,
        asOfUtc: '2026-12-28T00:00:00Z',
      });
    }
    if (path === `/api/v1/workspaces/${WS_B}/membership`) return json({}, 404);
    return json({}, 404);
  });

  render(<App/>);
  fireEvent.click(await screen.findByRole('button', { name: 'Sign in' }));
  expect(await screen.findByRole('heading', { name: 'Workspace unavailable' })).toBeTruthy();
  expect(screen.queryByText('Workspace A')).toBeNull();
  expect(screen.queryByRole('heading', { name: 'My work' })).toBeNull();
});
