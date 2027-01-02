// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1/"}
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { EngineeringIntent } from '../src/pages/engineering-intent';
import { createScope, DataScope } from '../src/session';

const workspace = '00000000-0000-0000-0000-000000000001';
const principal = '00000000-0000-0000-0000-000000000002';
const project = '00000000-0000-0000-0000-000000000003';
const profile = '00000000-0000-0000-0000-000000000004';
const task = '00000000-0000-0000-0000-000000000005';
const run = '00000000-0000-0000-0000-000000000006';
const repository = '00000000-0000-0000-0000-000000000007';
const base = '/api/v1/workspaces/' + workspace;
const revision = 'fixture-revision';
const sourceDigest = 'a'.repeat(64);
const candidateDigest = 'D'.repeat(64);
const confirmApply = 'Apply exact local candidate';
const changes = [
  { path: 'src/added.txt', before: null, after: { encoding: 'utf-8', content: 'Added file' } },
  { path: 'src/deleted.txt', before: { encoding: 'utf-8', content: 'Deleted file' }, after: null },
  { path: 'src/updated.txt', before: { encoding: 'utf-8', content: 'Old content' },
    after: { encoding: 'utf-8', content: 'Updated file' } },
];

afterEach(() => { cleanup(); vi.restoreAllMocks(); buildStatus = 202; Reflect.deleteProperty(window, 'confluxorLocalApply'); });

function openConfirmation(label: string) {
  fireEvent.click(screen.getByRole('button', { name: label }));
  return within(screen.getByRole('dialog', { name: label }));
}

let buildStatus = 202;
async function reachCandidate() {
  await reachExecute();
  await screen.findByRole('heading', { name: 'Verified local Build candidate' });
}

async function reachExecute() {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  let operation: string | undefined;
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const { pathname } = new URL(String(input));
    const method = init?.method ?? 'GET';
    if (pathname === base + '/projects') {
      return Response.json({ projects: [{ id: project, workspace, owner: principal, visibility: 'personal', name: 'Local project' }], after: null });
    }
    if (pathname === base + '/projects/' + project + '/profiles') {
      return Response.json({ profiles: [{ id: profile, name: 'Local profile', revision: 1 }], after: null });
    }
    if (pathname === base + '/engineering/intents' && method === 'POST') {
      const request = JSON.parse(String(init?.body));
      operation = request.operation;
      expect(operation).toMatch(/^[a-f0-9-]{36}$/);
      expect(request).toMatchObject({ project, profile, profileRevision: 1, mode: 'Build' });
      return Response.json({
        project, profile, profileRevision: 1, task, taskRevision: revision, run, mode: 'Build', state: 'AwaitingSourceAndAuthority',
      });
    }
    const intent = base + '/engineering/intents/' + operation;
    expect(pathname).toContain(intent + '/');
    const path = pathname.slice(intent.length);
    if (method === 'POST') expect(init?.body).toBeUndefined();
    if (path === '/source') return Response.json({ run, repository, digest: sourceDigest, state: 'AwaitingExecutionAuthority' });
    if (path === '/execute') return Response.json({ status: 'Applied', state: null }, { status: buildStatus });
    if (path === '/candidate' && buildStatus !== 202) return new Response(null, { status: 404 });
    if (path === '/candidate') {
      return Response.json({ changes, reportDigest: 'E'.repeat(64),
        evidence: { run, taskRevision: revision, baseRevisions: { [repository]: sourceDigest }, diffDigest: candidateDigest,
          changedFiles: changes.map(change => change.path), checks: [{ name: 'protected-check', exitCode: 0 }], outstandingRisks: [] },
      });
    }
    return new Response(null, { status: 404 });
  });
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><EngineeringIntent principal={principal}/></DataScope>);
  fireEvent.click(await screen.findByRole('button', { name: 'Project intent from a prompt' }));
  await screen.findByRole('option', { name: /Local project/ });
  fireEvent.change(screen.getByLabelText('Project', { exact: true }), { target: { value: project } });
  await screen.findByRole('option', { name: /Local profile/ });
  fireEvent.change(screen.getByLabelText('Code profile revision'), { target: { value: profile + ':1' } });
  fireEvent.change(screen.getByLabelText('Engineering prompt'), { target: { value: 'Apply the fixture changes.' } });
  fireEvent.change(screen.getByLabelText('Intent mode'), { target: { value: 'Build' } });
  fireEvent.click(openConfirmation('Record provisional intent').getByRole('button', { name: 'Confirm' }));
  await screen.findByRole('button', { name: 'Capture registered local source' });
  fireEvent.click(openConfirmation('Capture registered local source').getByRole('button', { name: 'Confirm' }));
  await screen.findByRole('button', { name: 'Execute local Build' });
  fireEvent.click(openConfirmation('Execute local Build').getByRole('button', { name: 'Confirm' }));

}

it('asks for no approval when the window says local apply is off', async () => {
  Object.assign(window, { confluxorLocalApply: 'off' });
  await reachCandidate();
  expect(screen.queryByRole('textbox', { name: /candidate digest/ })).toBeNull();
  expect(screen.queryByRole('button', { name: confirmApply })).toBeNull();
  expect(screen.getByText('This setup does not apply changes to your folder.')).toBeTruthy();
});

it('separates the form and each result stage, and quiets the refresh once a candidate is shown', async () => {
  await reachCandidate();
  expect(screen.getByRole('button', { name: confirmApply })).toBeTruthy();
  const form = screen.getByLabelText('Engineering prompt').closest('fieldset')!;
  expect(form.classList.contains('form')).toBe(true);
  expect(form.parentElement!.classList.contains('flow')).toBe(true);
  expect(screen.getByRole('heading', { name: 'Verified local Build candidate' }).closest('.flow')).toBeTruthy();
  expect(screen.getByRole('button', { name: 'Refresh local candidate' }).classList.contains('quiet')).toBe(true);
});

it('says what the prompt needs once it is left empty', async () => {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async () => Response.json({
    projects: [{ id: project, workspace, owner: principal, visibility: 'personal', name: 'Local project' }], after: null }));
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><EngineeringIntent principal={principal}/></DataScope>);
  fireEvent.click(await screen.findByRole('button', { name: 'Project intent from a prompt' }));
  fireEvent.blur(screen.getByLabelText('Engineering prompt'));
  expect(screen.getByText('Enter a prompt of up to 8,192 UTF-8 bytes without null characters.')).toBeTruthy();
});

it('names the check when the server refuses the Build, and does not report a missing record', async () => {
  buildStatus = 422;
  await reachExecute();
  expect(await screen.findByText(/The server refused this Build\. A failing check is the usual cause/)).toBeTruthy();
  expect(await screen.findByText('No candidate was produced for this Build.')).toBeTruthy();
  expect(screen.queryByText(/record is unavailable/)).toBeNull();
});
