// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';

const identity = '/api/v1/local-identity';
const actor = '30000000-0000-0000-0000-000000000001';
const workspace = '30000000-0000-0000-0000-000000000002';
const project = { workspace, id: '30000000-0000-0000-0000-000000000003', owner: actor, name: 'Fixture project', visibility: 'personal' };

function transport(projects: () => Response) {
  Object.defineProperty(window, 'webkit', { configurable: true, value: { messageHandlers: { confluxorAccount: {
    postMessage: vi.fn().mockResolvedValue({ accessToken: 'synthetic-owner-session', expiresIn: 600 }),
  } } } });
  const writes: string[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    if ((init?.method ?? 'GET') !== 'GET') writes.push(path);
    if (path === identity) return Response.json({ available: true, account: true });
    if (path === '/api/v1/identity') return Response.json({ principalId: actor });
    if (path === '/api/v1/session/workspaces') return Response.json({
      defaultPersonalWorkspace: workspace,
      entries: [{ id: workspace, relation: 'active', membershipRevision: 1, displayName: 'Readiness fixture' }],
      nextAfter: null, asOfUtc: '2026-12-14T00:00:00Z',
    });
    if (path === `/api/v1/workspaces/${workspace}/membership`)
      return Response.json({ workspace, principal: actor, role: 'Administrator', status: 'Active', revision: 1 });
    if (path === `/api/v1/workspaces/${workspace}/projects`) return projects();
    return new Response(null, { status: 404 });
  });
  return writes;
}

const page = (projects: unknown[]) => () => Response.json({ projects, after: null, personalCreationAllowed: true });
async function steps() {
  const list = await screen.findByRole('list', { name: 'Setup progress' });
  return within(list).getAllByRole('listitem').map(item => item.textContent);
}

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(window, 'webkit');
  vi.restoreAllMocks();
  history.replaceState(null, '', '/');
});

it('shows that a project is the next step when none exists, without changing anything', async () => {
  const writes = transport(page([]));
  render(<App/>);
  expect(await steps()).toEqual(['Personal workspace: Done', 'Project: Not created yet', 'Provider: Not set up for engineering',
    'Spending and compute limits: Not set up', 'Engineering execution: Not set up']);
  expect(screen.getByText('Next step: create a project.')).toBeTruthy();
  expect(writes.filter(path => path !== identity)).toEqual([]);
});

it('moves the next step to engineering execution once a project exists', async () => {
  transport(page([project]));
  render(<App/>);
  expect(await steps()).toEqual(['Personal workspace: Done', 'Project: Done', 'Provider: Not set up for engineering',
    'Spending and compute limits: Not set up', 'Engineering execution: Not set up']);
  expect(screen.getByText('Next step: set up engineering execution.')).toBeTruthy();
});

it.each([
  ['the service does not offer projects', () => new Response(null, { status: 404 })],
  ['the project response is not valid', page([{ ...project, workspace: actor }])],
])('does not guess the project state when %s, and can check again', async (_, response) => {
  let current: () => Response = response;
  transport(() => current());
  render(<App/>);
  expect(await steps()).toContain('Project: Could not be checked');
  expect(screen.queryByText(/^Next step:/)).toBeNull();
  current = page([project]);
  fireEvent.click(screen.getByRole('button', { name: 'Check setup again' }));
  expect(await screen.findByText('Project: Done')).toBeTruthy();
});

it('creates the first project from the portal and then shows the step as done', async () => {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  let existing: unknown[] = [];
  const sent: unknown[] = [];
  transport(() => page(existing)());
  const reads = vi.mocked(globalThis.fetch).getMockImplementation()!;
  vi.mocked(globalThis.fetch).mockImplementation(async (input, init) => {
    if (init?.method !== 'POST') return reads(input, init);
    const body = JSON.parse(String(init.body)) as { name: string };
    sent.push(body);
    existing = [{ ...project, name: body.name }];
    return Response.json(existing[0]);
  });
  render(<App/>);
  fireEvent.blur(await screen.findByRole('textbox', { name: 'Project name' }));
  expect(screen.getByText('Enter a project name.')).toBeTruthy();
  fireEvent.change(await screen.findByRole('textbox', { name: 'Project name' }), { target: { value: 'First project' } });
  fireEvent.click(screen.getByRole('button', { name: 'Create project' }));
  fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
  expect(await screen.findByText('Project: Done')).toBeTruthy();
  expect(sent).toEqual([{ operation: expect.stringMatching(/^[0-9a-f-]{36}$/), name: 'First project', visibility: 'personal' }]);
  expect(screen.queryByRole('textbox', { name: 'Project name' })).toBeNull();
});

function practiceBridge(reply: () => Promise<unknown>) {
  const sent: unknown[] = [];
  const handlers = (window as unknown as { webkit: { messageHandlers: Record<string, unknown> } }).webkit.messageHandlers;
  handlers.confluxorPractice = { postMessage: (message: unknown) => { sent.push(message); return reply(); } };
  return sent;
}

it('offers no practice setup unless the window provides it', async () => {
  transport(page([project]));
  render(<App/>);
  await screen.findByText('Project: Done');
  expect(screen.queryByRole('button', { name: 'Set up a practice run' })).toBeNull();
});

it('asks the window for a practice setup with only the workspace and project', async () => {
  transport(page([project]));
  const sent = practiceBridge(() => Promise.resolve(true));
  render(<App/>);
  fireEvent.click(await screen.findByRole('button', { name: 'Set up a practice run' }));
  expect(await screen.findByText('Restarting Confluxor. This window will open again.')).toBeTruthy();
  expect(sent).toEqual([{ workspace, project: project.id }]);
});

it('reports a cancelled practice setup and allows another attempt', async () => {
  transport(page([project]));
  practiceBridge(() => Promise.reject(new Error('private native detail')));
  render(<App/>);
  const button = await screen.findByRole('button', { name: 'Set up a practice run' });
  fireEvent.click(button);
  expect(await screen.findByText('Practice setup did not start. Nothing was changed.')).toBeTruthy();
  expect(screen.queryByText(/private native detail/)).toBeNull();
  expect((button as HTMLButtonElement).disabled).toBe(false);
});

function failing(path: string, response: () => Response) {
  const writes = transport(page([]));
  const served = vi.mocked(globalThis.fetch).getMockImplementation()!;
  vi.mocked(globalThis.fetch).mockImplementation(async (input, init) =>
    new URL(String(input), location.origin).pathname === path ? response() : served(input, init));
  return writes;
}

it('refuses a withdrawn membership without offering setup', async () => {
  const writes = failing(`/api/v1/workspaces/${workspace}/membership`, () =>
    Response.json({ workspace, principal: actor, role: 'Administrator', status: 'Suspended', revision: 2 }));
  render(<App/>);
  expect(await screen.findByRole('heading', { name: 'Personal workspace unavailable' })).toBeTruthy();
  expect(screen.queryByRole('list', { name: 'Setup progress' })).toBeNull();
  expect(writes.filter(path => path.includes('/projects'))).toEqual([]);
});

it('offers a retry when execution readiness cannot be read', async () => {
  failing('/api/v1/local-identity/engineering', () => new Response(null, { status: 503 }));
  render(<App/>);
  expect(await screen.findByRole('button', { name: 'Try loading the workspace again' })).toBeTruthy();
});

it.each([
  ['an administrative read is denied', () => new Response(null, { status: 403 })],
  ['another workspace answers', () => Response.json({
    projects: [{ ...project, workspace: '30000000-0000-0000-0000-0000000000ff' }], after: null, personalCreationAllowed: true,
  })],
])('leaves the project step unknown when %s', async (_case, response) => {
  failing(`/api/v1/workspaces/${workspace}/projects`, response);
  render(<App/>);
  expect(await steps()).toContain('Project: Could not be checked');
  expect(screen.queryByText('Fixture project')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Create project' })).toBeNull();
});

it('goes straight to engineering for an already configured profile', async () => {
  failing('/api/v1/local-identity/engineering', () => Response.json({ available: true }));
  render(<App/>);
  expect(await screen.findByRole('button', { name: 'Open engineering workspace' })).toBeTruthy();
  expect(screen.queryByRole('list', { name: 'Setup progress' })).toBeNull();
});
