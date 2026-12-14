import { pendingResponse } from './pending-response';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { webcrypto } from 'node:crypto';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { Finance, Usage } from '../src/pages/financial';
import { Incidents, Policies, Recovery, Sources } from '../src/pages/workspace-operations';
import { Members } from '../src/pages/membership-admin';
import Platform from '../src/pages/platform';
import Workspace from '../src/pages/workspace';

const workspace = '00000000-0000-0000-0000-000000000001';
const member = '00000000-0000-0000-0000-000000000002';
const rule = '00000000-0000-0000-0000-000000000003';
const job = '00000000-0000-0000-0000-000000000004';
const dispatch = '00000000-0000-0000-0000-000000000005';
const base = '/api/v1/workspaces/' + workspace;
const row = { principal:member, role:0, status:1, revision:4 };
const response = (value: unknown, status = 200) => new Response(status === 204 ? null : JSON.stringify(value), { status });

beforeEach(() => {
  vi.stubGlobal('crypto', webcrypto);
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; this.dispatchEvent(new Event('close')); };
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function confirm(label: string) {
  fireEvent.click(screen.getByRole('button', { name:label }));
  fireEvent.click(within(screen.getByRole('dialog', { name:label })).getByRole('button', { name:'Confirm' }));
}

function scoped(ui: React.ReactNode, respond: (path: URL, init?: RequestInit) => Response | Promise<Response>, current = workspace) {
  const verify = vi.fn(async () => undefined);
  const { scope } = createScope('local-fixture', current, vi.fn(), new AbortController().signal);
  scope.verify = verify;
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => respond(new URL(String(input)), init));
  return { view:render(<DataScope scope={scope}>{ui}</DataScope>), verify, fetch };
}

it('requires a current membership revision and refuses a stale role mutation without silently retrying', async () => {
  const mutations: URL[] = [];
  const { verify } = scoped(<Members/>, (url, init) => {
    if (init?.method === 'PUT') {
      mutations.push(url);
      return response({},409);
    }
    if (url.pathname === base + '/members') return response([row]);
    if (url.pathname.endsWith('membership-history')) return response([{ membership:row }]);
    if (url.pathname.endsWith('/balance')) return response({ version:8, balance:{ remainingUsd:10 } });
    return response({ modes:[] });
  });
  fireEvent.click(await screen.findByRole('button', { name:/Manage member/ }));
  await screen.findByRole('region', { name:'Current member authority' });
  confirm('Change role');
  expect((await screen.findByRole('alert')).textContent).toContain('Stale revision');
  expect(mutations.map(url => url.pathname + url.search)).toEqual([base + '/members/' + member + '/role?revision=4&role=Administrator']);
  expect(verify).toHaveBeenCalledTimes(1);
  expect((screen.getByRole('button', { name:'Change role' }) as HTMLButtonElement).disabled).toBe(true);
});

it('holds exact credit version and validates decimal precision before sending an adjustment', async () => {
  let posted: unknown;
  scoped(<Members/>, (url, init) => {
    if (url.pathname.endsWith('/credit-adjustments')) {
      posted = JSON.parse(String(init?.body));
      return response({ beforeUsd:5, afterUsd:7.25 });
    }
    if (url.pathname === base + '/members') return response([row]);
    if (url.pathname.endsWith('membership-history')) return response([{ membership:row }]);
    if (url.pathname.endsWith('/balance')) return response({ version:3, balance:{ remainingUsd:5 } });
    return response({ modes:[] });
  });
  fireEvent.click(await screen.findByRole('button', { name:/Manage member/ }));
  fireEvent.change(screen.getByLabelText('Reason', { exact:true }), { target:{ value:'  Verified fixture change  ' } });
  fireEvent.change(screen.getByLabelText('Amount in USD'), { target:{ value:'2.1234567' } });
  expect((screen.getByRole('button', { name:'Apply versioned credit change' }) as HTMLButtonElement).disabled).toBe(true);
  expect(posted).toBeUndefined();
  fireEvent.change(screen.getByLabelText('Amount in USD'), { target:{ value:'2.25' } });
  await waitFor(() => expect((screen.getByRole('button', { name:'Apply versioned credit change' }) as HTMLButtonElement).disabled).toBe(false));
  confirm('Apply versioned credit change');
  await screen.findByRole('heading', { name:'Credit before and after' });
  expect(posted).toEqual({ operation:expect.stringMatching(/^[0-9a-f-]{36}$/), version:3, change:1, usd:2.25, reason:'Verified fixture change' });
});

it('starts with explicit read-only settings and never fetches proposed configuration APIs', async () => {
  const { fetch } = scoped(<Workspace route={{ mode:'admin', workspace, page:'setup', args:[] }}/>,
    () => { throw new Error('Unexpected management request'); });
  expect(screen.getByRole('heading', { name:'Set up a personal installation' })).toBeTruthy();
  expect(screen.getByText(/Amazon Cognito/)).toBeTruthy();
  fireEvent.change(screen.getByRole('searchbox'), { target:{ value:'rotation' } });
  const table = screen.getByRole('table', { name:'Platform configuration availability' });
  expect(table.textContent).toContain('Credential operator');
  expect(table.textContent).not.toContain('Provider registration');
  expect(fetch).not.toHaveBeenCalled();
});

it('renders per-client financial scope and preserves both known zero and unknown measurements', async () => {
  const { fetch } = scoped(<Finance personal/>, url => {
    if (url.pathname.endsWith('/balance')) return response({ version:2, balance:null });
    return response({ version:1, workspace, view:'self-financial', source:'Private evidence', freshness:'Current',
      fromUtc:url.searchParams.get('from'), untilUtc:url.searchParams.get('until'), data:{
        knownSettledUsd:0, heldUsd:null, unknownExposureUsd:null,
        trends:[{ admissionDayUtc:'2026-12-08', knownSettledUsd:0, inputTokens:null, outputTokens:15 }]
      },
    });
  });
  await screen.findByText('Known settlement', { exact:true });
  const cash = screen.getByRole('table', { name:'Known settled charges (USD per UTC admission day)', hidden:true });
  const tokens = screen.getByRole('table', { name:'Observed input tokens (tokens per UTC admission day)', hidden:true });
  expect(within(cash).getByText('0')).toBeTruthy();
  expect(within(tokens).getAllByText('Unavailable')).toHaveLength(2);
  expect(within(tokens).queryByText('0')).toBeNull();
  expect(fetch.mock.calls.map(([url]) => new URL(String(url)).pathname)).toEqual([base + '/balance', base + '/observability/self-financial']);
});

it('acknowledges only the selected open incident and exact revision', async () => {
  const changes: URL[] = [];
  const incident = { rule, revision:5, policyVersion:2, state:'Open' };
  scoped(<Incidents/>, (url, init) => {
    if (init?.method === 'POST') { changes.push(url); return response({},409); }
    if (url.pathname.endsWith('/incidents')) return response([incident]);
    if (url.pathname.endsWith('/policies')) return response([{ rule, version:1, threshold:99 }]);
    if (url.pathname.endsWith('/versions')) return response([{ policy:{ rule, version:2, threshold:10 } }]);
    return response([]);
  });
  fireEvent.click(await screen.findByRole('button', { name:/Inspect incident/ }));
  await screen.findByText('10', { exact:true });
  expect(screen.queryByText('99', { exact:true })).toBeNull();
  confirm('Acknowledge incident');
  expect((await screen.findByRole('alert')).textContent).toContain('Stale revision');
  expect(changes.map(url => url.pathname + url.search)).toEqual([base + '/observability/incidents/' + rule + '/ack?revision=5']);
  expect((screen.getByRole('button', { name:'Acknowledge incident' }) as HTMLButtonElement).disabled).toBe(true);
});

it('reviews and commits only the explicit incident policy draft', async () => {
  let body: Record<string, unknown> | undefined;
  scoped(<Policies/>, (_url, init) => {
    if (init?.method === 'POST') { body = JSON.parse(String(init.body)); return response(null,204); }
    return response([]);
  });
  fireEvent.change(screen.getByLabelText('Threshold in metric units'), { target:{ value:'3.5' } });
  fireEvent.click(screen.getByRole('button', { name:'Review rule version' }));
  expect(body).toBeUndefined();
  fireEvent.change(screen.getByLabelText('Threshold in metric units'), { target:{ value:'2.5' } });
  expect(screen.queryByRole('button', { name:'Record policy version' })).toBeNull();
  fireEvent.click(screen.getByRole('button', { name:'Review rule version' }));
  confirm('Record policy version');
  await screen.findByText('Policy version recorded.');
  expect(body).toMatchObject({ threshold:2.5, version:1, enabled:true, baseline:null });
});

it('applies an existing recovery receipt by job, dispatch and exact durable version', async () => {
  const changes: URL[] = [];
  scoped(<Recovery/>, (url, init) => {
    if (init?.method === 'POST') {
      changes.push(url);
      return response({ status:'Reconciled' });
    }
    return response([{ job, dispatch, version:6, reason:'Pending fixture receipt' }]);
  });
  fireEvent.click(await screen.findByRole('button', { name:'Inspect receipt' }));
  expect(changes).toEqual([]);
  confirm('Apply recorded receipt');
  await screen.findByText('Reconciled', { exact:true });
  expect(changes.map(url => url.pathname + url.search)).toEqual([base + '/reconciliation/' + job + '/receipts/' + dispatch + '?version=6']);
});

it('retains measured instance observations and swaps incomplete samples for unavailable evidence', async () => {
  const { fetch } = scoped(<Platform route={{ mode:'admin', workspace:'', args:[], page:'operations' }}/>, () =>
    response({ version:1, freshness:'Current', source:'local fixture',
      latest:{ processCpuCores:.27, residentBytes:4096 }, timings:[{ operation:'catalog', p95Ms:4.25 }],
      history:[{ observedAt:'2026-12-08T07:59:00Z', processCpuCores:.15 },
        { observedAt:'2026-12-08T08:00:00Z', processCpuCores:null }] }), '');
  const chart = await screen.findByRole('table', { name:'CPU utilization (effective cores)', hidden:true });
  expect(within(chart).getByText('0.15')).toBeTruthy();
  expect(within(chart).getAllByText('Unavailable')).toHaveLength(2);
  expect(within(screen.getByRole('table', { name:'Operation latency in milliseconds' })).getByText('4.25')).toBeTruthy();
  expect(fetch).toHaveBeenCalledTimes(1);
});

it('keeps workspace financial scope bound to the committed date and category until Apply is selected', async () => {
  const adminReads: URL[] = [];
  scoped(<Finance/>, url => {
    adminReads.push(url);
    const scoped = url.searchParams.get('dimension') === 'provider';
    return response({ version:1, workspace, view:'financial', source:'Ledger receipt',
      fromUtc:url.searchParams.get('from'), untilUtc:url.searchParams.get('until'),
      data:{knownSettledUsd:scoped ? 2.25 : 4.5, unknownExposureUsd:null,
        attribution:scoped ? [{dimension:'provider',value:'fixture-local',knownUsd:2.25,unknown:1}] : []} });
  });
  await screen.findByText('4.5');
  fireEvent.change(screen.getByLabelText('Attribution dimension'), { target:{ value:'provider' } });
  expect(adminReads).toHaveLength(1);
  expect(adminReads[0]?.pathname).toBe(base + '/observability/financial');
  expect(screen.queryByText('fixture-local')).toBeNull();
  fireEvent.click(screen.getByRole('button', { name:'Apply range' }));
  const evidence = await screen.findByRole('table', { name:'Cost by specified attribution dimension' });
  expect(within(evidence).getByText('fixture-local')).toBeTruthy();
  expect(within(evidence).getByText('2.25')).toBeTruthy();
  expect(adminReads[1]?.searchParams.get('dimension')).toBe('provider');
  expect(screen.queryByRole('region', { name:'Current credit balance' })).toBeNull();
});

it('removes a settled incident from acknowledgement and prevents a repeated write', async () => {
  let acknowledged = false;
  const posts: URL[] = [];
  scoped(<Incidents/>, (url, init) => {
    if (init?.method === 'POST') { posts.push(url); acknowledged = true; return response(null,204); }
    if (url.pathname.endsWith('/incidents')) return response([{
      rule, revision:acknowledged ? 6 : 5, policyVersion:2, state:acknowledged ? 'Acknowledged' : 'Escalated',
    }]);
    if (url.pathname.endsWith('/history')) return response(acknowledged ? [{ transition:'Acknowledged', actor:member }] : [{ transition:'Opened' }]);
    return response([]);
  });
  fireEvent.click(await screen.findByRole('button', { name:/Inspect incident/ }));
  const history = await screen.findByRole('table', { name:'Incident transitions' });
  expect(within(history).getByText('Opened')).toBeTruthy();
  confirm('Acknowledge incident');
  await waitFor(() => expect(within(screen.getByRole('table', { name:'Incident transitions' })).getByText('Acknowledged')).toBeTruthy());
  expect((screen.getByRole('button', { name:'Acknowledge incident' }) as HTMLButtonElement).disabled).toBe(true);
  expect(posts.map(url => url.search)).toEqual(['?revision=5']);
});

it('creates an invitation only for the confirmed verified principal and initial revision', async () => {
  const writes: URL[] = [];
  scoped(<Members/>, (url, init) => {
    if (init?.method === 'PUT') { writes.push(url); return response(null,204); }
    return response([]);
  });
  const principal = screen.getByLabelText('Verified principal ID');
  const invite = screen.getByRole('button', { name:'Create invitation' }) as HTMLButtonElement;
  fireEvent.change(principal, { target:{ value:'external identity' } });
  expect(invite.disabled).toBe(true);
  fireEvent.change(principal, { target:{ value:member } });
  expect(invite.disabled).toBe(false);
  confirm('Create invitation');
  await screen.findByText('Invitation recorded.');
  expect(writes.map(url => url.pathname + url.search)).toEqual([base + '/members/' + member + '/invitation?revision=0']);
});

it('scopes source reconciliation and versioned mapping to the selected connector and container', async () => {
  const writes: { method:string; path:string; query: Record<string, string> }[] = [];
  const source = { connection:rule, container:'tools/source', version:8, mappingVersion:3, enabled:true };
  scoped(<Sources/>, (url, init) => {
    if (init?.method === 'POST' || init?.method === 'PUT') {
      writes.push({ method:init.method, path:url.pathname, query:Object.fromEntries(url.searchParams) });
      return response(null,204);
    }
    if (url.pathname === base + '/work-sources') return response([source]);
    if (url.pathname.endsWith('/members')) return response([row]);
    if (url.pathname.endsWith('/mappings')) return response([{ account:'fixture-account', principal:member }]);
    if (url.pathname.endsWith('/history')) return response([{ version:8, result:'First retained checkpoint' }]);
    return response(source);
  });
  fireEvent.click(await screen.findByRole('button', { name:'Manage tools/source' }));
  fireEvent.click(screen.getByRole('button', { name:'View source history' }));
  await screen.findByText('First retained checkpoint');
  confirm('Reconcile source scan');
  await screen.findByText('The source operation was acknowledged by the Worker.');
  fireEvent.click(await screen.findByRole('button', { name:'Edit mapping' }));
  expect((screen.getByLabelText('Verified workspace principal') as HTMLSelectElement).value).toBe(member);
  fireEvent.change(screen.getByLabelText('Verified workspace principal'), { target:{ value:'' } });
  confirm('Save versioned mapping');
  await waitFor(() => expect(writes).toEqual([
    { method:'POST', path:base + '/work-sources/' + rule + '/sync', query:{ container:'tools/source', reconcile:'true' } },
    { method:'PUT', path:base + '/work-sources/' + rule + '/mapping', query:{ container:'tools/source', account:'fixture-account', version:'3' } },
  ]));
});

it('keeps named, personal and workspace activity on their separate API paths', async () => {
  const { fetch } = scoped(<><Usage/><Usage personal/><Usage member={member}/></>, url => response({
    fromUtc:url.searchParams.get('fromUtc'), toUtc:url.searchParams.get('toUtc'),
    modes:[{mode:0,distinctCompleted:4},{mode:1,distinctCompleted:3},{mode:2,distinctCompleted:0},{mode:'Other',distinctCompleted:null}],
  }));
  await waitFor(() => expect(fetch).toHaveBeenCalledTimes(3));
  for (const name of ['Personal activity','Workspace activity','Member usage']) {
    const region = screen.getByRole('region', { name });
    const outcomes = await within(region).findByRole('table', { name: 'Task outcomes by execution mode' });
    const analyze = within(outcomes).getByRole('row', { name: /^Analyze/ });
    const build = within(outcomes).getByRole('row', { name: /^Build/ });
    const assist = within(outcomes).getByRole('row', { name: /^Assist/ });
    const unknown = within(outcomes).getByRole('row', { name: /^Other/ });
    expect(within(analyze).getByRole('cell', { name: /^4$/ })).toBeTruthy();
    expect(within(build).getByRole('cell', { name: /^3$/ })).toBeTruthy();
    expect(within(assist).getByRole('cell', { name: /^0$/ })).toBeTruthy();
    const completedIndex = within(outcomes).getAllByRole('columnheader').findIndex(cell => cell.textContent === 'Completed');
    expect(completedIndex).toBeGreaterThan(0);
    expect(within(unknown).getAllByRole('cell')[completedIndex]?.textContent).toBe('Unavailable');
  }
  expect(new Set(fetch.mock.calls.map(([url]) => new URL(String(url)).pathname))).toEqual(new Set([
    base + '/activity', base + '/activity/self', base + '/members/' + member + '/activity',
  ]));
});

it('checks the selected funding ledger and exact decimal limit before registering a workspace allowance', async () => {
  const writes: URL[] = [];
  scoped(<Workspace route={{ mode:'admin', workspace, page:'finance', args:[] }}/>, (url, init) => {
    if (init?.method === 'PUT') { writes.push(url); return response(null,204); }
    if (url.pathname.endsWith('/financial')) return response({ workspace, version:1, view:'financial',
      fromUtc:url.searchParams.get('from'), untilUtc:url.searchParams.get('until'), data:{} });
    return response({});
  });
  const panel = screen.getByRole('region', { name:'Register a workspace funding allowance' });
  const limit = within(panel).getByLabelText('Limit in USD');
  const opening = within(panel).getByLabelText('Opening consumption in USD');
  const register = within(panel).getByRole('button', { name:'Register funding allowance' }) as HTMLButtonElement;
  fireEvent.change(limit, { target:{ value:'1.1234567' } });
  expect(register.disabled).toBe(true);
  fireEvent.change(limit, { target:{ value:'10.25' } });
  fireEvent.change(opening, { target:{ value:'11' } });
  expect(register.disabled).toBe(true);
  expect(writes).toEqual([]);
  fireEvent.change(within(panel).getByLabelText('Funding route'), { target:{ value:'PrepaidMonetaryCredit' } });
  fireEvent.change(opening, { target:{ value:'0.10' } });
  confirm('Register funding allowance');
  await screen.findByText('Workspace funding allowance recorded.');
  expect(writes).toHaveLength(1);
  expect(writes[0]?.pathname).toMatch(new RegExp('^' + base + '/funding-allowances/[a-f0-9-]{36}$'));
  expect(Object.fromEntries(writes[0]!.searchParams)).toEqual({
    funding:'PrepaidMonetaryCredit', limitUsd:'10.25', openingConsumedUsd:'0.10',
  });
  expect(register.disabled).toBe(true);
});

it('withdraws and reinvites only against the current member revision', async () => {
  let current = row;
  const writes: URL[] = [];
  scoped(<Members/>, (url, init) => {
    if (init?.method === 'PUT') {
      const revision = Number(url.searchParams.get('revision'));
      if (revision !== current.revision) return response({},409);
      writes.push(url);
      current = { ...current, status:url.pathname.endsWith('/disabled') ? 2 : 0, revision:revision + 1 };
      return response(null,204);
    }
    if (url.pathname === base + '/members') return response([current]);
    if (url.pathname.endsWith('membership-history')) return response([{ membership:current }]);
    return response({});
  });
  fireEvent.click(await screen.findByRole('button', { name:/Manage member/ }));
  const history = screen.getByRole('region', { name:'Membership history' });
  await within(history).findByText(/"revision": 4/);
  confirm('Disable membership');
  await within(history).findByText(/"revision": 5/);
  await screen.findByRole('button', { name:'Reinvite member' });
  confirm('Reinvite member');
  await waitFor(() => expect(writes.map(url => url.pathname + url.search)).toEqual([
    base + '/members/' + member + '/disabled?revision=4',
    base + '/members/' + member + '/invitation?revision=5',
  ]));
  await waitFor(() => expect(within(screen.getByRole('table', { name:'Workspace members' })).getByText('Invited')).toBeTruthy());
});

it.each(['incident', 'membership'] as const)('replaces the pending first %s history after a committed mutation', async family => {
  const incident = family === 'incident';
  const stale = pendingResponse();
  const refreshedIncidents = pendingResponse();
  let historyReads = 0;
  let writes = 0;
  const current = () => ({ ...row, revision:4 + writes, status:writes ? 2 : 1 });
  scoped(incident ? <Incidents/> : <Members/>, (url, init) => {
    if (init?.method === 'PUT' || init?.method === 'POST') {
      writes++;
      return response(null, 204);
    }
    if (url.pathname.endsWith('history')) {
      historyReads++;
      if (historyReads === 1) return stale.promise;
      return response(incident ? [{ transition:'Current acknowledgement' }] : [{ membership:current(), note:'Current withdrawal' }]);
    }
    if (url.pathname.endsWith('/members')) return response([current()]);
    if (url.pathname.endsWith('/incidents')) return writes ? refreshedIncidents.promise : response([{ rule, revision:4, policyVersion:1, state:'Open' }]);
    if (url.pathname.endsWith('/activity') || url.pathname.endsWith('/balance')) return response({});
    return response([]);
  });
  fireEvent.click(await screen.findByRole('button', { name:incident ? /Inspect incident/ : /Manage member/ }));
  await waitFor(() => expect(historyReads).toBe(1));
  confirm(incident ? 'Acknowledge incident' : 'Disable membership');
  await waitFor(() => expect(writes).toBe(1));
  await act(async () => {
    stale.resolve(response(incident ? [{ transition:'Obsolete snapshot' }] : [{ membership:row, note:'Obsolete snapshot' }]));
    await stale.promise;
  });
  const history = await screen.findByRole(incident ? 'table' : 'region', { name:incident ? 'Incident transitions' : 'Membership history' });
  await within(history).findByText(incident ? 'Current acknowledgement' : 'Current withdrawal');
  expect(history.textContent).not.toContain('Obsolete snapshot');
  if (incident) {
    refreshedIncidents.resolve(response([{ rule, revision:5, policyVersion:1, state:'Acknowledged' }]));
    await waitFor(() => expect((screen.getByRole('button', { name:'Acknowledge incident' }) as HTMLButtonElement).disabled).toBe(true));
  }
  expect(writes).toBe(1);
});

it('assigns current active members to distinct roles at the selected backlog revision', async () => {
  const writes: URL[] = [];
  scoped(<Workspace route={{ mode:'admin', workspace, page:'backlog', args:[job] }}/>, (url, init) => {
    if (init?.method === 'PUT') { writes.push(url); return response(null, 204); }
    if (url.pathname.endsWith('/members')) return response([row, { principal:dispatch, status:'Active' }, { principal:rule, status:2 }]);
    return response({ id:job, revision:'source-8' });
  });
  const owner = await screen.findByLabelText('Owner');
  const delegate = screen.getByLabelText('Delegate');
  await within(owner).findByRole('option', {name:member});
  expect(within(owner).queryByRole('option', {name:rule})).toBeNull();
  fireEvent.change(owner, {target:{value:member}});
  fireEvent.change(delegate, {target:{value:member}});
  const apply = screen.getByRole('button', {name:'Apply assignment'}) as HTMLButtonElement;
  expect(apply.disabled).toBe(true);
  fireEvent.change(delegate, {target:{value:dispatch}});
  confirm('Apply assignment');
  await screen.findByText('Assignment recorded.');
  expect(writes.map(url => [url.pathname, Object.fromEntries(url.searchParams)])).toEqual([
    [base + '/backlog/' + job + '/assignment', {revision:'source-8', owner:member, delegatePrincipal:dispatch}],
  ]);
  expect(apply.disabled).toBe(true);
});

it('limits comparison requests to the committed provider and follows the exact authorized run cursor', async () => {
  const cohort = 'a'.repeat(64);
  const requests: URL[] = [];
  scoped(<Workspace route={{ mode:'admin', workspace, page:'providers', args:[] }}/>, url => {
    requests.push(url);
    if (url.pathname.endsWith('/runs')) return response(url.searchParams.has('after') ?
      {runs:[], nextAfter:null} : {runs:[{task:job, run:rule, mode:'Analyze'}], nextAfter:dispatch});
    return response({ version:1, workspace, view:'providers', fromUtc:url.searchParams.get('from'), untilUtc:url.searchParams.get('until'),
      data:[{cohort, model:'Fixture qualified revision', attempts:3, unknown:null}] });
  });
  await screen.findByText('Fixture qualified revision');
  fireEvent.change(screen.getByLabelText('Provider identity'), {target:{value:'  local-fixture  '}});
  expect(requests).toHaveLength(1);
  fireEvent.click(screen.getByRole('button', {name:'Apply range'}));
  fireEvent.click(await screen.findByRole('button', {name:'Inspect my matching runs'}));
  const run = await screen.findByRole('link', {name:'Inspect run'});
  expect(run.getAttribute('href')).toBe('/console/user/'+workspace+'/runs/'+job+'/'+rule);
  fireEvent.click(screen.getByRole('button', {name:'Next matching runs'}));
  await waitFor(() => expect((screen.getByRole('button', {name:'Next matching runs'}) as HTMLButtonElement).disabled).toBe(true));
  expect(requests.filter(url => url.pathname.endsWith('/providers')).map(url => url.searchParams.get('provider'))).toEqual([null, 'local-fixture']);
  expect(requests.filter(url => url.pathname.endsWith('/runs')).map(url => [url.searchParams.get('cohort'),url.searchParams.get('after')])).toEqual([[cohort,null],[cohort,dispatch]]);
});

it.each([true,false])('keeps suppressed technical quality evidence out of the visible daily metrics (suppressed %s)', async suppressed => {
  scoped(<Workspace route={{ mode:'admin', workspace, page:'quality', args:[] }}/>, url =>
    response({ version:1, workspace, view:'quality', fromUtc:url.searchParams.get('from'), untilUtc:url.searchParams.get('until'),
      data:{suppressed, metrics:[{measure:'Known accepted builds'}],trends:[
        {admissionDayUtc:'2026-12-07',suppressed:false,verified:0},{admissionDayUtc:'2026-12-08',suppressed:true,verified:9721}]} }));
  if (suppressed) {
    await screen.findByText('Technical measures suppressed for this cohort.');
    expect(screen.queryByText('Known accepted builds')).toBeNull();
  } else {
    await screen.findByText('Known accepted builds');
    const daily = screen.getByRole('table', {name:'Daily technical verification coverage'});
    expect(daily.textContent).toContain('2026-12-07');
    expect(daily.textContent).toContain('2026-12-08');
  }
  expect(screen.queryByText('9721')).toBeNull();
});

it('renders scoped workflow observations and exposes current incidents from the separate authority path', async () => {
  const {fetch} = scoped(<Workspace route={{ mode:'admin', workspace, page:'overview', args:[] }}/>, url =>
    url.pathname.endsWith('/incidents') ? response([{rule,state:'Escalated',severity:'high'}]) :
      response({version:1, workspace, view:'execution', fromUtc:url.searchParams.get('from'),untilUtc:url.searchParams.get('until'),
        data:{workflows:12,eligibleQueuedJobs:0,pendingClarification:null,workflowStates:[{state:'Completed',count:9}]}}));
  const states = await screen.findByRole('table', {name:'Parent workflow states'});
  expect(within(states).getByText('Completed')).toBeTruthy();
  const incidents = await screen.findByRole('table', {name:'Retained workspace incident states'});
  expect(incidents.textContent).toContain(rule);
  expect(new Set(fetch.mock.calls.map(([input]) => new URL(String(input)).pathname))).toEqual(new Set([base+'/observability/execution',base+'/observability/incidents']));
});

it('revalidates authority when a membership change is denied and sends no repeat write', async () => {
  let writes = 0;
  const {verify} = scoped(<Members/>, (url, init) => {
    if (init?.method === 'PUT') { writes++; return response({},403); }
    if (url.pathname.endsWith('/members')) return response([{...row, role:'Administrator',status:'Active'}]);
    if (url.pathname.endsWith('membership-history')) return response([{membership:{...row, role:'Administrator',status:'Active'}},{membership:row}]);
    return response({});
  });
  fireEvent.click(await screen.findByRole('button',{name:/Manage member/}));
  await within(screen.getByRole('region',{name:'Membership history'})).findByRole('table',{hidden:true});
  fireEvent.change(screen.getByLabelText('New role'),{target:{value:'Engineer'}});
  confirm('Change role');
  await screen.findByRole('alert');
  expect(writes).toBe(1);
  expect(verify).toHaveBeenCalledTimes(2);
});

it('reviews current and paged policy versions without offering edits for an externally defined baseline', async () => {
  const reads: URL[] = [];
  scoped(<Workspace route={{mode:'admin',workspace,page:'governance',args:[]}}/>, url => {
    reads.push(url);
    return url.pathname.endsWith('/versions') ? response(url.searchParams.has('after') ? [] : [{policy:{rule,version:3}}]) :
      response([{rule,version:3,metric:'QueueAgeSeconds',enabled:true,baseline:{source:'retained'}}]);
  });
  fireEvent.click(await screen.findByRole('button',{name:/Inspect rule/}));
  await screen.findByText(/Use the operator policy workflow/);
  expect(screen.queryByRole('button',{name:'Review rule version'})).toBeNull();
  fireEvent.click(await screen.findByRole('button',{name:'Next policy versions'}));
  await waitFor(() => expect(reads.some(url => url.searchParams.get('after') === '3')).toBe(true));
  expect(screen.getByRole('region',{name:'Selected rule and baselines'})).toBeTruthy();
});

it('filters the incident queue, uses exact current-policy fallback and clears inaccessible records on refresh', async () => {
  let denied = false;
  scoped(<Workspace route={{mode:'admin',workspace,page:'incidents',args:[]}}/>, url => {
    if (url.pathname.endsWith('/incidents')) return denied ? response({},403) : response([
      {rule, state:'Open', policyVersion:1, revision:3},{rule:job, state:'Closed',policyVersion:2,revision:4}]);
    if (url.pathname.endsWith('/policies')) return response([{rule,version:1,threshold:11}]);
    return response([]);
  });
  await screen.findByRole('option',{name:'Open'});
  fireEvent.change(screen.getByLabelText('Incident state'),{target:{value:'Open'}});
  await waitFor(() => expect(screen.getAllByRole('button',{name:/Inspect incident/})).toHaveLength(1));
  fireEvent.click(screen.getByRole('button',{name:/Inspect incident/}));
  await screen.findByText('11');
  denied = true;
  fireEvent.click(screen.getByRole('button',{name:'Refresh incidents'}));
  await screen.findByRole('alert');
  expect(screen.queryByRole('region',{name:'Incident evidence and acknowledgement'})).toBeNull();
  expect(screen.queryByRole('button',{name:/Inspect incident/})).toBeNull();
});

it('uses one diagnostic ID for submission, status and optional task telemetry', async () => {
  const calls: [string,string][] = [];
  scoped(<Platform route={{mode:'admin',workspace:'',page:'incidents',args:[]}}/>, (url, init) => {
    if (url.pathname.endsWith('/operations')) return response({version:1,history:[],timings:[],latest:{scheduler:{reconciliation:3}},activeAlerts:2});
    calls.push([init?.method ?? 'GET',url.pathname]);
    return response(url.pathname.endsWith('/telemetry') ? {span:'Captured span'} : {state:init?.method === 'PUT' ? 'Accepted' : 'Completed'});
  });
  const submit = screen.getByRole('button',{name:'Submit queue check'}) as HTMLButtonElement;
  const status = screen.getByRole('button',{name:'Check status'}) as HTMLButtonElement;
  expect(status.disabled).toBe(true);
  const diagnostic = screen.getByLabelText('Diagnostic ID') as HTMLInputElement;
  fireEvent.change(diagnostic,{target:{value:'not-a-uuid'}});
  expect(submit.disabled).toBe(true);
  fireEvent.change(diagnostic,{target:{value:''}});
  fireEvent.click(submit);
  await screen.findByText('Accepted');
  expect(diagnostic.value).toMatch(/^[a-f0-9-]{36}$/);
  const path = '/api/v1/tasks/'+diagnostic.value;
  fireEvent.click(status);
  await screen.findByText('Completed');
  fireEvent.click(screen.getByRole('button',{name:'View task telemetry'}));
  await screen.findByText('Captured span');
  expect(calls).toEqual([['PUT',path],['GET',path],['GET',path+'/telemetry']]);
  fireEvent.change(diagnostic,{target:{value:member}});
  expect(screen.queryByText('Captured span')).toBeNull();
  expect(screen.queryByText('Completed')).toBeNull();
});

it.each(['overview','providers','governance'] as const)('uses scope-appropriate readiness and retained measurements in %s', async page => {
  const calls: {path:string;authorization:boolean}[] = [];
  scoped(<Platform route={{mode:'admin',workspace:'',page,args:[]}}/>, (url,init) => {
    calls.push({path:url.pathname,authorization:new Headers(init?.headers).has('authorization')});
    if (url.pathname.startsWith('/health/')) return response({profile:'Transport fixture'});
    return response({version:1,source:'Evidence A',freshness:'Current',history:[],timings:[],activeAlerts:2,latest:{
      observedAt:'2026-12-08T10:00:00Z',providers:[{name:'Qualified local provider'}],scheduler:{queued:5,running:2,paused:false,activeLeases:1,reconciliation:0,retryClaims:0},
      authenticationDenials:5,authorizationDenials:6,databaseHealth:'Available',schemaReadiness:'Current'}});
  });
  if (page === 'overview') await screen.findByText('Ready',{exact:true});
  if (page === 'providers') await screen.findByText('Qualified local provider');
  if (page === 'governance') await screen.findByText('Transport fixture');
  expect(calls.filter(call => call.path.startsWith('/health/')).every(call => !call.authorization)).toBe(true);
  expect(calls.filter(call => call.path.startsWith('/api/'))).toEqual([{path:'/api/v1/observability/operations',authorization:true}]);
});

it('rechecks telemetry freshness, handles an empty worker sample and rejects malformed measurements', async () => {
  let malformed = false;
  scoped(<Platform route={{mode:'admin',workspace:'',page:'operations',args:[]}}/>, () =>
    response(malformed ? {version:2,history:[],timings:[],latest:null} : {version:1,history:[],timings:[],latest:null}));
  await screen.findByText('Waiting for the first retained sample.');
  fireEvent.change(screen.getByLabelText('Refresh interval'),{target:{value:'300000'}});
  malformed = true;
  fireEvent.click(screen.getByRole('button',{name:'Refresh now'}));
  expect((await screen.findByRole('alert')).textContent).toContain('Invalid instance telemetry');
  expect(screen.queryByText('Waiting for the first retained sample.')).toBeNull();
});

it.each([['configuration','Optional telemetry export'],['finance','Global funding and usage']])('keeps the retained %s guidance read-only without machine credentials', (page, heading) => {
  const {fetch} = scoped(<Platform route={{mode:'admin',workspace:'',page,args:[]}}/>, () => {
    throw new Error('Unexpected machine management call');
  });
  expect(screen.getByRole('heading',{name:heading})).toBeTruthy();
  expect(screen.getByRole('table',{name:'Platform configuration availability'})).toBeTruthy();
  expect(fetch).not.toHaveBeenCalled();
});

it('reconciles an unacknowledged funding allowance using the original operation and exact amounts',async()=>{
  const writes:URL[]=[];
  const committed=new Map<string,string>();
  scoped(<Workspace route={{mode:'admin',workspace,page:'finance',args:[]}}/>,(url,init)=>{
    if(init?.method==='PUT'){
      writes.push(url);
      const prior=committed.get(url.pathname);
      if(prior!==undefined)expect(prior).toBe(url.search);
      committed.set(url.pathname,url.search);
      if(writes.length===1)throw new TypeError('Acknowledgement unavailable');
      return response(null,204);
    }
    if(url.pathname.endsWith('/financial'))return response({workspace,version:1,view:'financial',
      fromUtc:url.searchParams.get('from'),untilUtc:url.searchParams.get('until'),data:{}});
    return response({});
  });
  const panel=within(screen.getByRole('region',{name:'Register a workspace funding allowance'}));
  const limit=panel.getByLabelText('Limit in USD');
  const submit=()=>confirm('Register funding allowance');
  fireEvent.change(limit,{target:{value:'10.00'}});submit();
  await panel.findByText(/Retry these values to reconcile the same allowance/);
  fireEvent.change(limit,{target:{value:'12'}});submit();await panel.findByText('Workspace funding allowance recorded.');
  fireEvent.change(limit,{target:{value:'10.0'}});submit();await panel.findByText('Workspace funding allowance recorded.');
  expect(writes.map(x=>x.searchParams.get('limitUsd'))).toEqual(['10.00','12','10.00']);
  expect(writes[0]?.href).toBe(writes[2]?.href);expect(writes[1]?.pathname).not.toBe(writes[0]?.pathname);
  expect(committed.size).toBe(2);
});
