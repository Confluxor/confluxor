import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { webcrypto } from 'node:crypto';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { createScope, DataScope, useAction } from '../src/session';
import Engineer from '../src/pages/engineer';
import { Investigation } from '../src/pages/execution';
import { OutcomeEditor, WeeklyReports } from '../src/pages/reports';
import { record } from '../src/api';

const workspace = '00000000-0000-0000-0000-000000000001';
const task = '00000000-0000-0000-0000-000000000002';
const run = '00000000-0000-0000-0000-000000000003';
const principal = '00000000-0000-0000-0000-000000000004';
const other = '00000000-0000-0000-0000-000000000005';
const base = '/api/v1/workspaces/' + workspace;
const runPath = base + '/backlog/' + task + '/runs/' + run;
const response = (value: unknown, status = 200) => new Response(status === 204 ? null : JSON.stringify(value), { status });

beforeEach(() => {
  vi.stubGlobal('crypto',webcrypto);
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; this.dispatchEvent(new Event('close')); };
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function open(ui: React.ReactNode, respond: (url: URL, init?: RequestInit) => Response) {
  const current = createScope('local-fixture', workspace, vi.fn(), new AbortController().signal);
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => respond(new URL(String(input)), init));
  render(<DataScope scope={current.scope}>{ui}</DataScope>);
  return { current, fetch };
}
function confirm(label: string) {
  fireEvent.click(screen.getByRole('button', { name:label }));
  fireEvent.click(within(screen.getByRole('dialog', { name:label })).getByRole('button', { name:'Confirm' }));
}

it.each(['Analyze', 'Assist', 'Build'])('submits a single %s under the current source revision', async mode => {
  let attempted: URL | undefined;
  open(<Engineer principal={principal} route={{ mode:'user', workspace, page:'tasks', args:[task] }}/>, (url, init) => {
    if (init?.method === 'POST') { attempted = url; return response({},202); }
    return url.pathname.endsWith('/backlog/' + task) ?
      response({ id:task, revision:'source-9', issue:{ title:'Exact fixture task' } }) : response([]);
  });
  await screen.findByRole('heading', { name:'Exact fixture task' });
  fireEvent.change(screen.getByLabelText('Execution mode'), { target:{ value:mode } });
  confirm('Start ' + mode);
  await waitFor(() => expect(attempted?.searchParams.get('mode')).toBe(mode));
  expect(attempted?.pathname).toMatch(new RegExp('^' + base + '/backlog/' + task + '/runs/[a-f0-9-]{36}$'));
  expect((screen.getByRole('button', { name:'Start ' + mode }) as HTMLButtonElement).disabled).toBe(true);
});

it('refuses a start when the authoritative source revision has moved after the task was displayed', async () => {
  let revision = 'current';
  const { fetch } = open(<Engineer principal={principal} route={{ mode:'user', workspace, page:'tasks', args:[task] }}/>,
    url => url.pathname.endsWith('/backlog/' + task)
      ? response({ id:task, revision, issue:{ title:'Source changed during review' } }) : response([]));
  await screen.findByRole('heading', { name:'Source changed during review' });
  revision = 'new';
  confirm('Start Analyze');
  expect((await screen.findByRole('alert')).textContent).toContain('Stale revision');
  expect(fetch.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false);
});

it('rejects mismatched evidence and retains filterable exact timing for a matching run', async () => {
  open(<Investigation task={task} run={run}/>, url => {
    if (url.searchParams.get('after') === '17') return response({
      version:1, workspace, task, run:other, stages:[], events:[{ state:'Unrelated private event' }],
    });
    return response({
      version:1, workspace, task, run, elapsedMs:120, source:'Retained evidence',
      stages:[{ role:'author', state:'Completed', funding:'Local' }, { role:'review', state:'NotRun' }],
      timings:[{ job:run, admittedAt:'2026-12-08T01:00:00.000Z', terminalAt:'2026-12-08T01:00:00.120Z' },
        { job:other, admittedAt:'unknown', terminalAt:null }],
      effects:[{ settlement:'Unknown' }], events:[{ state:'Committed' }], nextAfter:17,
    });
  });
  await screen.findByText('Retained evidence', { exact:true });
  const table = screen.getByRole('table', { name:'Stage and queue timing from the database clock' });
  expect(within(table).getByText('unknown', { exact:true })).toBeTruthy();
  expect(screen.getByText('120', { exact:true })).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name:'Next event page' }));
  expect((await screen.findByRole('alert')).textContent).toContain('does not match this run');
  expect(screen.queryByText('Unrelated private event')).toBeNull();
  expect(screen.queryByText('Committed')).toBeNull();
});

it('records reviewed outcomes with exact run and version without invoking publication', async () => {
  const writes: { path:string; body:unknown }[] = [];
  open(<OutcomeEditor task={task}/>, (url, init) => {
    if (init?.method === 'POST') {
      writes.push({ path:url.pathname, body:JSON.parse(String(init.body)) });
      return response({ status:'Applied' });
    }
    return response({ revision:2, runs:[{ run, taskRevision:'source-3', mode:'Analyze' }], outcomes:[] });
  });
  fireEvent.click(screen.getByRole('button', { name:'Load outcome history' }));
  fireEvent.change(await screen.findByLabelText('Reviewed run'), { target:{ value:run } });
  fireEvent.change(screen.getByLabelText('Disposition'), { target:{ value:'Accepted' } });
  const recordOutcome = screen.getByRole('button', { name:'Record reviewed outcome' }) as HTMLButtonElement;
  expect(recordOutcome.disabled).toBe(true);
  fireEvent.click(screen.getByRole('checkbox', { name:/I reviewed this exact/ }));
  fireEvent.click(recordOutcome);
  await screen.findByText('Applied', { exact:true });
  expect(writes).toEqual([{ path:base + '/reports/tasks/' + task + '/outcomes', body:{
    operation:expect.stringMatching(/^[a-f0-9-]{36}$/), expectedRevision:2, run,
    candidateDigest:null, reportDigest:null, disposition:'Accepted', supersedes:null, materialRework:false,
  } }]);
});

it('keeps suppressed weekly report cohorts absent from charts and blocks payloads that include suppressed data', async () => {
  const { fetch } = open(<WeeklyReports workspace={workspace} admin/>, (url) =>
    response({ scope:'aggregate', state:'suppressed', subject:null,
      report:url.searchParams.get('week') === '2026-12-07' ? { adoption:{ eligibleHumans:1 } } : null }));
  fireEvent.change(screen.getByLabelText('Week starting Monday (UTC)'), { target:{ value:'2026-12-07' } });
  fireEvent.click(screen.getByRole('button', { name:'View weekly reports' }));
  expect((await screen.findByRole('alert')).textContent).toContain('Invalid suppressed report envelope');
  expect(screen.queryByRole('table', { name:'Reporting interval, freshness and coverage' })).toBeNull();
  expect(new Set(fetch.mock.calls.map(([url]) => new URL(String(url)).searchParams.get('week'))).size).toBe(4);
});

it('aborts a pending effect when authority is discarded even if the network ignores cancellation', async () => {
  let release: ((value: Response) => void) | undefined;
  const scope = createScope('local-fixture', workspace, vi.fn(), new AbortController().signal);
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(() => new Promise(resolve => { release = resolve; }));
  function Command() {
    const effect = useAction<string>();
    return <><button onClick={() => void effect.run(request =>
      request(runPath + '/cancel', value => String(record(value).receipt), { method:'POST' }))}>Cancel current run</button>
      {effect.result && <p>{effect.result}</p>}</>;
  }
  render(<DataScope scope={scope.scope}><Command/></DataScope>);
  fireEvent.click(screen.getByRole('button', { name:'Cancel current run' }));
  await waitFor(() => expect(release).toBeDefined());
  scope.dispose();
  release?.(response({ receipt:'Late effect UI state' }));
  await waitFor(() => expect(fetch.mock.calls[0]![1]?.signal?.aborted).toBe(true));
  expect(screen.queryByText('Late effect UI state')).toBeNull();
});

it('discards a pending confirmed mutation if current authority is revoked before the request', async () => {
  let allow: (() => void) | undefined;
  const scope = createScope('local-fixture', workspace, vi.fn(), new AbortController().signal);
  scope.scope.verify = () => new Promise(resolve => { allow = resolve; });
  const send = vi.fn(async request => request(runPath + '/cancel', record, { method:'POST' }));
  function Command() {
    const action = useAction();
    return <button type="button" onClick={() => void action.run(send)}>Confirm run cancellation</button>;
  }
  render(<DataScope scope={scope.scope}><Command/></DataScope>);
  fireEvent.click(screen.getByRole('button', { name:'Confirm run cancellation' }));
  await waitFor(() => expect(allow).toBeDefined());
  scope.dispose();
  await act(async () => { allow?.(); });
  expect(send).not.toHaveBeenCalled();
});
