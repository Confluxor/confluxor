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

it('requires the exact named reporting grant and shows only bound weeks and visible measures', async () => {
  const reads: URL[] = [];
  open(<WeeklyReports workspace={workspace} principal={principal} admin/>, url => {
    reads.push(url);
    if (url.pathname.endsWith('/members')) return response([{principal:other},{principal:null}]);
    const week = url.searchParams.get('week')!;
    if (week === '2026-11-23') return response({scope:'member',subject:other,state:'suppressed',report:null});
    const until = new Date(Date.parse(week+'T00:00:00Z')+7*86_400_000).toISOString();
    return response({scope:'member',subject:other,state:'frozen',report:{
      workspace, fromUtc:week+'T00:00:00Z', toUtc:until, suggestions:[], outcomes:{accepted:0},
      metering:{tokensPerAcceptedTask:null},tasks:[{task},{task:'bad'}],
    }});
  });
  fireEvent.change(screen.getByLabelText('Week starting Monday (UTC)'),{target:{value:'2026-12-07'}});
  fireEvent.change(screen.getByLabelText('Report scope'),{target:{value:'member'}});
  const submit = screen.getByRole('button',{name:'View weekly reports'}) as HTMLButtonElement;
  expect(submit.disabled).toBe(true);
  fireEvent.change(screen.getByLabelText('Named member ID'),{target:{value:other}});
  fireEvent.click(submit);
  const coverage = await screen.findByRole('table',{name:'Reporting interval, freshness and coverage'});
  expect(coverage.textContent).toContain('suppressed');
  const zero = screen.getByRole('table',{name:'Weekly accepted outcomes (accepted tasks)',hidden:true});
  expect(within(zero).getAllByText('0')).toHaveLength(3);
  expect(screen.getAllByRole('link',{name:/Inspect task/})).toHaveLength(3);
  expect(reads.filter(url => url.pathname === base+'/reports/members/'+other).map(url => url.searchParams.get('week')).sort())
    .toEqual(['2026-11-16','2026-11-23','2026-11-30','2026-12-07']);
  fireEvent.change(screen.getByLabelText('Report scope'),{target:{value:'self'}});
  expect(screen.queryByRole('table',{name:'Reporting interval, freshness and coverage'})).toBeNull();
});

it.each([undefined,other])('denies a self-report whose subject cannot be bound to current principal %s', async expected => {
  open(<WeeklyReports workspace={workspace} principal={expected}/>, () =>
    response({scope:'self',subject:principal,state:'suppressed',report:null}));
  fireEvent.click(screen.getByRole('button',{name:'View weekly reports'}));
  expect((await screen.findByRole('alert')).textContent).toContain('authorization scope could not be verified');
  expect(screen.queryByRole('table',{name:'Reporting interval, freshness and coverage'})).toBeNull();
});

it('keeps personal financial reads confined to the submitted Monday and clears the projection on range change', async () => {
  const reads: URL[] = [];
  open(<WeeklyReports workspace={workspace} principal={principal}/>, url => {
    reads.push(url);
    return response({knownSettledUsd:12.25,unknownExposure:null});
  });
  const week = screen.getByLabelText('Week starting Monday (UTC)');
  const button = screen.getByRole('button',{name:'My cost per accepted task'}) as HTMLButtonElement;
  fireEvent.change(week,{target:{value:'2026-12-08'}});
  expect(button.disabled).toBe(true);
  fireEvent.change(week,{target:{value:'2026-12-07'}});
  fireEvent.click(button);
  await screen.findByText('12.25');
  expect(reads.map(url => url.pathname+url.search)).toEqual([base+'/reports/self/financial?week=2026-12-07']);
  fireEvent.change(week,{target:{value:'2026-11-30'}});
  expect(screen.queryByText('12.25')).toBeNull();
});

it('binds a reviewed correction to the prior same-run outcome and resets confirmation after edits', async () => {
  const sent: Record<string,unknown>[] = [];
  const digest = 'f'.repeat(64);
  open(<OutcomeEditor task={task}/>, (_url,init) => {
    if (init?.method === 'POST') { sent.push(JSON.parse(String(init.body))); return response({state:'Recorded'}); }
    return response({revision:9,runs:[{run,taskRevision:'source-2',mode:'Build',candidateDigest:digest,reportDigest:digest}],
      outcomes:[{run,operation:principal,disposition:'Accepted',materialRework:true},{run:other,operation:other,disposition:'Cancelled'}]});
  });
  fireEvent.click(screen.getByRole('button',{name:'Load outcome history'}));
  fireEvent.change(await screen.findByLabelText('Reviewed run'),{target:{value:run}});
  const prior = screen.getByLabelText('Earlier outcome to supersede');
  expect(within(prior).queryByRole('option',{name:/Cancelled/})).toBeNull();
  fireEvent.change(prior,{target:{value:principal}});
  const rework = screen.getByLabelText('Material rework') as HTMLInputElement;
  expect(rework.checked).toBe(true);
  const confirm = screen.getByLabelText(/I reviewed this exact/);
  fireEvent.click(confirm);
  fireEvent.click(rework);
  expect((confirm as HTMLInputElement).checked).toBe(false);
  fireEvent.change(screen.getByLabelText('Disposition'),{target:{value:'Rejected'}});
  fireEvent.click(confirm);
  fireEvent.click(screen.getByRole('button',{name:'Record reviewed outcome'}));
  await screen.findByText('Recorded');
  expect(sent).toEqual([{operation:expect.stringMatching(/^[a-f0-9-]{36}$/),expectedRevision:9,run,candidateDigest:digest,reportDigest:digest,disposition:'Rejected',supersedes:principal,materialRework:false}]);
});
