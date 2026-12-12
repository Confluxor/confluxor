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
const revision = 'fixture-revision';
const baseline = 'a'.repeat(64);
const file = 'src/message.txt';
const base = '/api/v1/workspaces/' + workspace;
const acquireSource = 'Acquire registered remote Git source';

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function confirm(label: string) {
  fireEvent.click(screen.getByRole('button', { name: label }));
  fireEvent.click(within(screen.getByRole('dialog', { name: label })).getByRole('button', { name: 'Confirm' }));
}

async function recordIntent(options: { remote?: boolean; mode?: 'Build' | 'Analyze'; imported?: boolean } = {}) {
  const { remote = true, mode = 'Build', imported = false } = options;
  const phases: string[] = [];
  let operation: string | undefined;
  let sourceAttempts = 0;
  let reviewAttempts = 0;
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const { pathname, search } = new URL(String(input));
    const method = init?.method ?? 'GET';
    if (pathname === base + '/projects') {
      return Response.json({ projects: [{ id: project, workspace, owner: principal, visibility: 'personal', name: 'Project' }], after: null });
    }
    if (pathname === base + '/projects/' + project + '/profiles') {
      return Response.json({ profiles: [{ id: profile, name: 'Profile', revision: 7, ...(remote ? { sourceKind: 'remote-git' } : {}) }], after: null });
    }
    if (pathname === base + '/engineering/intents' && method === 'POST') {
      const command = JSON.parse(String(init?.body));
      operation = command.operation;
      expect(operation).toMatch(/^[a-f0-9-]{36}$/);
      expect(command).toEqual({ operation, project, profile, profileRevision: 7, mode,
        ...(imported ? { importedTask: task, expectedTaskRevision: revision } : { prompt: 'Update the fixture.' }),
      });
      return Response.json({ project, profile, profileRevision: 7, task, taskRevision: revision, run, mode,
        state: 'AwaitingSourceAndAuthority' });
    }
    const intent = base + '/engineering/intents/' + operation;
    expect(pathname.startsWith(intent + '/')).toBe(true);
    expect(search).toBe('');
    expect(init?.body).toBeUndefined();
    expect((init?.headers as Headers).get('Authorization')).toBe('Bearer fixture');
    const path = pathname.slice(intent.length);
    phases.push(method + ' ' + path);
    if (path === '/source') {
      return Response.json({ run: ++sourceAttempts === 1 ? task : run, repository, digest: baseline, state: 'AwaitingExecutionAuthority' });
    }
    if (path === '/execute') return Response.json({ status: 'Applied', state: 'Queued' }, { status: 202 });
    expect(path).toBe('/candidate');
    if (++reviewAttempts === 1) return new Response(null, { status: 404 });
    return Response.json({
      evidence: { run, taskRevision: revision, baseRevisions: { [repository]: reviewAttempts === 2 ? '1'.repeat(64) : baseline },
        diffDigest: 'D'.repeat(64), changedFiles: [file], checks: [{ name: 'protected-check', exitCode: 0 }], outstandingRisks: [] },
      changes: [{ path: file, before: { encoding: 'utf-8', content: 'Before' }, after: { encoding: 'utf-8', content: 'After' } }],
      reportDigest: 'E'.repeat(64),
    });
  });
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><EngineeringIntent principal={principal} imported={imported ? { task, revision } : undefined}/></DataScope>);
  fireEvent.click(await screen.findByRole('button', { name: imported ? 'Project intent for this task' : 'Project intent from a prompt' }));
  await screen.findByRole('option', { name: /Project ·/ });
  fireEvent.change(screen.getByLabelText('Project', { exact: true }), { target: { value: project } });
  await screen.findByRole('option', { name: remote ? /Profile · remote Git · revision 7/ : /Profile · revision 7/ });
  fireEvent.change(screen.getByLabelText('Code profile revision'), { target: { value: profile + ':7' } });
  if (!imported) fireEvent.change(screen.getByLabelText('Engineering prompt'), { target: { value: 'Update the fixture.' } });
  fireEvent.change(screen.getByLabelText('Intent mode'), { target: { value: mode } });
  confirm('Record provisional intent');
  await screen.findByText('Provisional intent recorded. Awaiting source and authority. No jobs were scheduled.');
  return phases;
}

it('queues an eligible remote Build and verifies its refreshed candidate without delivery controls', async () => {
  const phases = await recordIntent();
  expect(window.location.hostname).toBe('console.test');
  expect(screen.queryByRole('button', { name: 'Capture registered local source' })).toBeNull();
  confirm(acquireSource);
  await screen.findByText('The source receipt could not be verified.');
  expect(screen.queryByRole('button', { name: 'Queue remote Build' })).toBeNull();
  confirm('Retry remote Git source acquisition');
  await screen.findByText('Remote Git source acquired and sealed for this Build.');
  confirm('Queue remote Build');
  await screen.findByText('Remote Build request: Applied · Queued.');
  await screen.findByText('A verified remote candidate is unavailable for this intent. Refresh to check again.');
  fireEvent.click(screen.getByRole('button', { name: 'Refresh remote candidate' }));
  await screen.findByText('The candidate could not be verified against the captured intent.');
  expect(screen.queryByRole('heading', { name: 'Verified remote Build candidate' })).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'Refresh remote candidate' }));
  await screen.findByRole('heading', { name: 'Verified remote Build candidate' });
  expect(screen.getByText('protected-check')).toBeTruthy();
  expect(screen.getByText('After', { exact: true })).toBeTruthy();
  expect(screen.queryByLabelText(/approve local apply/)).toBeNull();
  expect(screen.queryByRole('button', { name: /apply|publish/i })).toBeNull();
  expect(phases).toEqual(['POST /source', 'POST /source', 'POST /execute', 'GET /candidate', 'GET /candidate', 'GET /candidate']);
});

it.each([{ remote: false }, { mode: 'Analyze' as const }, { imported: true }])
  ('keeps ineligible remote workflow controls hidden for %j', async options => {
    const phases = await recordIntent(options);
    expect(screen.queryByRole('button', { name: acquireSource })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Queue remote Build' })).toBeNull();
    expect(phases).toEqual([]);
  });
