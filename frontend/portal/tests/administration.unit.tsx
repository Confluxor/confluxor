import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { webcrypto } from 'node:crypto';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { Finance } from '../src/pages/financial';
import { Incidents, Policies, Recovery } from '../src/pages/workspace-operations';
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

function scoped(ui: React.ReactNode, respond: (path: URL, init?: RequestInit) => Response, current = workspace) {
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
