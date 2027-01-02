// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';

const identity = '/api/v1/local-identity';
const actor = '30000000-0000-0000-0000-000000000001';
const workspace = '30000000-0000-0000-0000-000000000002';
const project = { workspace, id: '30000000-0000-0000-0000-000000000003', owner: actor, name: 'Fixture project', visibility: 'personal' };

function transport(projects: () => Response, handlers: object) {
  Object.defineProperty(window, 'webkit', { configurable: true, value: { messageHandlers: { ...handlers, confluxorAccount: {
    postMessage: vi.fn().mockResolvedValue({ accessToken: 'synthetic-owner-session', expiresIn: 600 }),
  } } } });
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === identity) return Response.json({ available: true, account: true });
    if (path === '/api/v1/identity') return Response.json({ principalId: actor });
    if (path === '/api/v1/session/workspaces') return Response.json({
      defaultPersonalWorkspace: workspace,
      entries: [{ id: workspace, relation: 'active', membershipRevision: 1, displayName: 'Project setup fixture' }],
      nextAfter: null, asOfUtc: '2026-12-14T00:00:00Z',
    });
    if (path === `/api/v1/workspaces/${workspace}/membership`)
      return Response.json({ workspace, principal: actor, role: 'Administrator', status: 'Active', revision: 1 });
    if (path === `/api/v1/workspaces/${workspace}/projects`) return projects();
    return new Response(null, { status: 404 });
  });
}

const missing = () => new Response(null, { status: 404 });
const panel = async () => (await screen.findByRole('list', { name: 'Setup progress' })).parentElement!;
const button = { name: 'Turn on project setup' };

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(window, 'webkit');
  vi.restoreAllMocks();
  history.replaceState(null, '', '/');
});

it('turns on project setup from the window that offers it', async () => {
  const postMessage = vi.fn().mockResolvedValue(true);
  transport(missing, { confluxorProjectSetup: { postMessage } });
  render(<App/>);
  const found = await panel();
  expect(found.textContent).toContain('This start does not include project setup.');
  fireEvent.click(within(found).getByRole('button', button));
  expect((await within(found).findByRole('status')).textContent).toBe('Restarting Confluxor. This window will open again.');
  expect(postMessage).toHaveBeenCalledExactlyOnceWith(null);
});

it('says nothing changed when the window refuses', async () => {
  transport(missing, { confluxorProjectSetup: { postMessage: vi.fn().mockRejectedValue(new Error('cancelled')) } });
  render(<App/>);
  const found = await panel();
  fireEvent.click(within(found).getByRole('button', button));
  expect((await within(found).findByRole('status')).textContent).toBe('Project setup was not turned on. Nothing was changed.');
  expect((within(found).getByRole('button', button) as HTMLButtonElement).disabled).toBe(false);
});

it('offers no restart when the window does not offer it', async () => {
  transport(missing, {});
  render(<App/>);
  expect(within(await panel()).queryByRole('button', button)).toBeNull();
});

it('offers no restart when projects can be read', async () => {
  transport(() => Response.json({ projects: [project], after: null, personalCreationAllowed: true }),
    { confluxorProjectSetup: { postMessage: vi.fn() } });
  render(<App/>);
  expect(within(await panel()).queryByRole('button', button)).toBeNull();
});
