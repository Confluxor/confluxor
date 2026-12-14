import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { Projects } from '../src/pages/projects';
import { createScope, DataScope } from '../src/session';

const workspace = '00000000-0000-0000-0000-000000000001';
const principal = '00000000-0000-0000-0000-000000000002';
const project = '00000000-0000-0000-0000-000000000003';
const profile = '00000000-0000-0000-0000-000000000004';
const policy = '00000000-0000-0000-0000-000000000005';
const sharedOwner = '00000000-0000-0000-0000-000000000006';
const createdProject = '00000000-0000-0000-0000-000000000007';
const base = '/api/v1/workspaces/' + workspace;
const projects = base + '/projects';
const members = projects + '/' + project + '/members';
const profiles = projects + '/' + project + '/profiles';

HTMLDialogElement.prototype.showModal = function () { this.open = true; };
HTMLDialogElement.prototype.close = function () { this.open = false; };
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function useFixture(role: 'Administrator' | 'Engineer', post?: (path: string, command: unknown) => Response) {
  const requests: Array<{ method: string; path: string; query: string; authorization: string | null }> = [];
  const commands: Array<{ path: string; body: unknown }> = [];
  let revision = 7;
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const { origin, pathname: path, search: query } = new URL(String(input));
    const method = init?.method ?? 'GET';
    const authorization = new Headers(init?.headers).get('Authorization');
    requests.push({ method, path, query, authorization });
    if (origin !== 'https://console.test' || authorization !== 'Bearer fixture')
      throw new Error('Unexpected request origin or authorization.');

    if (method === 'POST') {
      const body: unknown = JSON.parse(String(init?.body));
      commands.push({ path, body });
      return post?.(path, body) ?? new Response(null, { status: 405 });
    }
    if (method !== 'GET') return new Response(null, { status: 405 });
    if (path === base + '/membership') return Response.json({ workspace, principal, status: 'Active', role, revision: 2 });
    if (path === projects) return Response.json({
      projects: [{ id: project, workspace, owner: sharedOwner, visibility: 'shared', name: 'Shared fixture' }],
      personalCreationAllowed: true, after: null,
    });
    if (path === members) return Response.json({ members: [], after: null });
    if (path === profiles) return Response.json({ profiles: [{ id: profile, name: 'Reviewed profile', revision }], after: null });
    return new Response(null, { status: 404 });
  });

  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  function view(open = true) {
    return <DataScope scope={scope}>{open && <Projects workspace={workspace} principal={principal}/>}</DataScope>;
  }
  return { requests, commands, view, advanceRevision: () => { revision++; } };
}

function openConfirmation(label: string) {
  fireEvent.click(screen.getByRole('button', { name: label }));
  return within(screen.getByRole('dialog', { name: label }));
}

function confirm(label: string) {
  fireEvent.click(openConfirmation(label).getByRole('button', { name: 'Confirm' }));
}

async function openSettings() {
  fireEvent.click(await screen.findByRole('button', { name: 'Settings for Shared fixture' }));
  const settings = within(screen.getByRole('region', { name: 'Settings for Shared fixture' }));
  await settings.findByRole('cell', { name: 'Reviewed profile' });
  return settings;
}

it('renders settings read-only to a shared-project engineer without member or mutation requests', async () => {
  const fixture = useFixture('Engineer');
  render(fixture.view());

  const settings = await openSettings();
  expect(settings.getByRole('cell', { name: '7' })).toBeTruthy();
  expect(settings.queryByRole('heading', { name: 'Project members' })).toBeNull();
  expect(settings.queryByRole('button', { name: 'Edit code profile Reviewed profile' })).toBeNull();
  expect(settings.queryByRole('button', { name: 'Create code profile' })).toBeNull();
  expect((screen.getByRole('option', { name: 'Shared (workspace administrators)' }) as HTMLOptionElement).disabled)
    .toBe(true);
  expect(fixture.requests.map(({ method, path }) => method + ' ' + path).sort()).toEqual([
    'GET ' + base + '/membership', 'GET ' + projects, 'GET ' + profiles,
  ]);
  expect(fixture.commands).toEqual([]);
});

it('refuses an already-open stale edit after profile refresh and submits only the reselected revision', async () => {
  const fixture = useFixture('Administrator', (path, command) => path === profiles &&
    typeof command === 'object' && command !== null && 'expectedRevision' in command && command.expectedRevision === 8
    ? Response.json({ id: profile, name: 'Edited profile', revision: 9 }) : new Response(null, { status: 409 }));
  render(fixture.view());

  const settings = await openSettings();
  const edit = () => {
    fireEvent.click(settings.getByRole('button', { name: 'Edit code profile Reviewed profile' }));
    fireEvent.change(settings.getByLabelText('Profile name'), { target: { value: 'Edited profile' } });
    fireEvent.change(settings.getByLabelText('Enrolled policy ID'), { target: { value: policy } });
  };
  edit();
  const stale = openConfirmation('Save code profile');
  expect(stale.getByText(/Update revision 7 of Reviewed profile/)).toBeTruthy();
  fixture.advanceRevision();
  fireEvent.click(settings.getByRole('button', { name: 'Refresh code profiles' }));
  await settings.findByText('The selected revision changed. Select the current profile before saving.');
  expect(settings.getByRole('cell', { name: '8' })).toBeTruthy();
  expect((settings.getByRole('button', { name: 'Save code profile' }) as HTMLButtonElement).disabled).toBe(true);
  fireEvent.click(stale.getByRole('button', { name: 'Confirm' }));
  expect(fixture.commands).toEqual([]);

  edit();
  confirm('Save code profile');
  await settings.findByText('Code profile Edited profile saved at revision 9.');
  expect(fixture.commands).toEqual([{ path: profiles, body: {
    profile, expectedRevision: 8, name: 'Edited profile', policy, operation: expect.stringMatching(/^[0-9a-f-]{36}$/),
  } }]);
});

it('verifies the exact creation receipt and reuses its pending operation after same-scope navigation', async () => {
  let attempts = 0;
  const fixture = useFixture('Engineer', path => {
    if (path !== projects) return new Response(null, { status: 404 });
    attempts++;
    return Response.json({ id: createdProject, workspace, owner: principal,
      visibility: 'personal', name: attempts === 1 ? 'Different name' : 'Personal fixture' }, { status: 201 });
  });
  const page = render(fixture.view());
  const fillName = async () => {
    const input = await screen.findByLabelText('Project name');
    fireEvent.change(input, { target: { value: 'Personal fixture' } });
  };
  await fillName();
  confirm('Create project');
  await screen.findByText('The project receipt does not match the requested creation.');
  expect(screen.queryByText('Project Personal fixture created.')).toBeNull();
  expect(screen.getByRole('button', { name: 'Retry project creation' })).toBeTruthy();

  page.rerender(fixture.view(false));
  page.rerender(fixture.view());
  await fillName();
  confirm('Retry project creation');
  await screen.findByText('Project Personal fixture created.');
  expect(fixture.commands).toHaveLength(2);
  expect(fixture.commands[0]).toEqual({ path: projects, body: {
    name: 'Personal fixture', visibility: 'personal', operation: expect.stringMatching(/^[0-9a-f-]{36}$/),
  } });
  expect(fixture.commands[1]).toEqual(fixture.commands[0]);
  expect((screen.getByLabelText('Project name') as HTMLInputElement).value).toBe('');
  expect(screen.queryByRole('button', { name: 'Retry project creation' })).toBeNull();
});
