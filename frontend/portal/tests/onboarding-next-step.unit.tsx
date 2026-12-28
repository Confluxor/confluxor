// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';

const identity = '/api/v1/local-identity';
const actor = '30000000-0000-0000-0000-000000000001';
const workspace = '30000000-0000-0000-0000-000000000002';
const project = { workspace, id: '30000000-0000-0000-0000-000000000003', owner: actor, name: 'Fixture project', visibility: 'personal' };

function transport(projects: () => Response, handlers: object = {}) {
  Object.defineProperty(window, 'webkit', { configurable: true, value: { messageHandlers: { ...handlers, confluxorAccount: {
    postMessage: vi.fn().mockResolvedValue({ accessToken: 'synthetic-owner-session', expiresIn: 600 }),
  } } } });
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === identity) return Response.json({ available: true, account: true });
    if (path === '/api/v1/identity') return Response.json({ principalId: actor });
    if (path === '/api/v1/session/workspaces') return Response.json({
      defaultPersonalWorkspace: workspace,
      entries: [{ id: workspace, relation: 'active', membershipRevision: 1, displayName: 'Next step fixture' }],
      nextAfter: null, asOfUtc: '2026-12-14T00:00:00Z',
    });
    if (path === `/api/v1/workspaces/${workspace}/membership`)
      return Response.json({ workspace, principal: actor, role: 'Administrator', status: 'Active', revision: 1 });
    if (path === `/api/v1/workspaces/${workspace}/projects`) return projects();
    return new Response(null, { status: 404 });
  });
}

const one = () => Response.json({ projects: [project], after: null, personalCreationAllowed: true });
const panel = async () => (await screen.findByRole('list', { name: 'Setup progress' })).parentElement!;

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(window, 'webkit');
  vi.restoreAllMocks();
  history.replaceState(null, '', '/');
});

it('says how to start project setup when the service does not offer projects', async () => {
  transport(() => new Response(null, { status: 404 }));
  render(<App/>);
  const text = (await panel()).textContent;
  expect(text).toContain('This start does not include project setup.');
  expect(text).toContain('choose 4 to stop, open it again and choose 7');
});

it('does not suggest another start when the project read fails for another reason', async () => {
  transport(() => new Response(null, { status: 503 }));
  render(<App/>);
  expect((await panel()).textContent).not.toContain('This start does not include project setup.');
});

it('says how to reach a practice run when this window does not offer one', async () => {
  transport(one);
  render(<App/>);
  const commands = within(await panel()).getByLabelText('Practice installation commands').textContent;
  expect(commands).toBe([
    'host/ConfluxorHost local --profile practice prepare --rehearsal',
    'host/ConfluxorHost local --profile practice start --engineering-setup',
    'host/ConfluxorHost local --profile practice portal',
  ].join('\n'));
});

it('leaves out the practice commands when the window offers the practice run', async () => {
  transport(one, { confluxorPractice: { postMessage: vi.fn() } });
  render(<App/>);
  expect(within(await panel()).queryByLabelText('Practice installation commands')).toBeNull();
});
