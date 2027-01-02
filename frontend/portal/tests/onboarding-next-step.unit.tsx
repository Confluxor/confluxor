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

// The page gets the same 404 for a start without project setup, default or named profile, and for access it lost.
// It cannot tell which installation to stop, so it must not give steps that stop one.
it('offers a safe recheck, and no restart steps, when the project read is not found', async () => {
  transport(() => new Response(null, { status: 404 }));
  render(<App/>);
  const found = await panel();
  expect(found.textContent).toContain('Your access may have changed, or this start may not include project setup.');
  expect(found.textContent).not.toMatch(/choose 4|choose 7|to stop|Quit Confluxor/);
  expect(within(found).getByRole('button', { name: 'Check setup again' })).toBeTruthy();
});

it('does not suggest another start when the project read fails for another reason', async () => {
  transport(() => new Response(null, { status: 503 }));
  render(<App/>);
  expect((await panel()).textContent).not.toContain('this start may not include project setup.');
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
