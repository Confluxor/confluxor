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

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function openConfirmation(label: string) {
  fireEvent.click(screen.getByRole('button', { name: label }));
  return within(screen.getByRole('dialog', { name: label }));
}

it('requires a fresh exact approval to recover an unconfirmed apply of the full verified manifest', async () => {
  const requests: string[] = [];
  let operation: string | undefined;
  let applyCount = 0;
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
    requests.push(method + ' ' + path);
    if (method === 'POST') expect(init?.body).toBeUndefined();
    if (path === '/source') return Response.json({ run, repository, digest: sourceDigest, state: 'AwaitingExecutionAuthority' });
    if (path === '/execute') return Response.json({ status: 'Applied', state: null }, { status: 202 });
    if (path === '/candidate') {
      return Response.json({ changes, reportDigest: 'E'.repeat(64),
        evidence: { run, taskRevision: revision, baseRevisions: { [repository]: sourceDigest }, diffDigest: candidateDigest,
          changedFiles: changes.map(change => change.path), checks: [{ name: 'protected-check', exitCode: 0 }], outstandingRisks: [] },
      });
    }
    expect(path).toBe('/candidate/' + candidateDigest + '/apply');
    return new Response(null, { status: ++applyCount === 1 ? 503 : 204 });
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

  const approval = () => screen.getByRole<HTMLInputElement>('textbox', { name: /Type the complete candidate digest/ });
  const apply = () => screen.getByRole<HTMLButtonElement>('button', { name: confirmApply });
  await screen.findByRole('heading', { name: 'Verified local Build candidate' });
  expect(screen.getByText('Create · src/added.txt')).toBeTruthy();
  expect(screen.getByText('Delete · src/deleted.txt')).toBeTruthy();
  expect(screen.getByText('src/updated.txt')).toBeTruthy();
  expect(apply().disabled).toBe(true);
  fireEvent.change(approval(), { target: { value: candidateDigest } });
  const confirmation = openConfirmation(confirmApply);
  expect(confirmation.getByText('Apply all 3 reviewed file changes in the registered source directory.')).toBeTruthy();
  expect(confirmation.getByText(/An interruption may leave some changes in place/)).toBeTruthy();
  fireEvent.click(confirmation.getByRole('button', { name: 'Confirm' }));

  await screen.findByText('Local apply could not be confirmed. Some changes may already be present.');
  expect(screen.queryByRole('button', { name: confirmApply })).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'Refresh local candidate' }));
  await screen.findByRole('heading', { name: 'Verified local Build candidate' });
  expect(approval().value).toBe('');
  expect(apply().disabled).toBe(true);
  expect(applyCount).toBe(1);
  fireEvent.change(approval(), { target: { value: candidateDigest } });
  fireEvent.click(openConfirmation(confirmApply).getByRole('button', { name: 'Confirm' }));
  await screen.findByText('The exact reviewed candidate was applied to the local source directory.');
  expect(requests).toEqual([
    'POST /source', 'POST /execute', 'GET /candidate', 'GET /candidate', 'POST /candidate/' + candidateDigest + '/apply',
    'GET /candidate', 'GET /candidate', 'POST /candidate/' + candidateDigest + '/apply',
  ]);
});
