import { useRef, useState } from 'react';
import { ApiError, record, rows, sameId, uuid, version } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Panel, Table } from '../ui';
import { keyColumns } from './data';

const prefix = '/api/v1/configuration/installation/funding/';
const invalid = () => new ApiError(0, 'Funding allocation could not be verified.');
const usd = (value: unknown): value is string => typeof value === 'string' && /^(0|[1-9]\d{0,24})(?:\.\d{1,6})?$/.test(value);
const micro = (value: string) => {
  const [whole, fraction = ''] = value.split('.');
  return BigInt(whole! + fraction.padEnd(6, '0'));
};

function effects(value: unknown, eligible: string[]) {
  const result = rows(value).map(({ workspace, before, after }) => {
    if (!uuid(workspace) || !eligible.some(id => sameId(id, workspace)) || !usd(before) || !usd(after)) throw invalid();
    return { workspace, before, after };
  });
  if (!result.length || result.length > 2 || new Set(result.map(row => row.workspace.toLowerCase())).size !== result.length)
    throw invalid();
  return result;
}

export function allocationPage(raw: unknown, resource: string) {
  const page = record(raw);
  if (page.schemaVersion !== 1 || page.resource !== resource || page.currency !== 'USD' ||
      !usd(page.ceiling) || !version(page.version) || typeof page.asOfUtc !== 'string' || !Number.isFinite(Date.parse(page.asOfUtc)) ||
      !Array.isArray(page.eligibleWorkspaces) ||
      page.eligibleWorkspaces.length > 64 || !page.eligibleWorkspaces.every(uuid)) throw invalid();
  const eligible = page.eligibleWorkspaces;
  const allocations = rows(page.allocations).map(({ workspace, ceiling, consumed, held }) => {
    if (!uuid(workspace) || !eligible.some(id => sameId(id, workspace)) || !usd(ceiling) || !usd(consumed) || !usd(held)) throw invalid();
    return { workspace, ceiling, consumed, held };
  });
  if (new Set(eligible.map(id => id.toLowerCase())).size !== eligible.length ||
      new Set(allocations.map(item => item.workspace.toLowerCase())).size !== allocations.length) throw invalid();
  const latest = page.latest === null ? null : record(page.latest);
  const reversible = latest && latest.version === page.version && (latest.action === 'create' || latest.action === 'transfer')
    ? effects(latest.effects, eligible) : null;
  return { ceiling: page.ceiling, asOfUtc: page.asOfUtc, head: page.version, eligible, allocations, reversible };
}

function AllocationActions({ route, state, actor }: {
  route: string; state: ReturnType<typeof allocationPage>; actor: string;
}) {
  const [action, setAction] = useState('create');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [amount, setAmount] = useState('');
  const request = useAction();
  const pending = useRef<{ plan: string; operation: string }>(null);
  const funding = (id: string) => state.allocations.find(row => row.workspace === id);
  const choices = action === 'create' ? state.eligible.filter(id => !funding(id)) : state.allocations.map(row => row.workspace);
  const valid = action === 'reverse' ? !!state.reversible : choices.includes(to) && usd(amount) && micro(amount) > 0n &&
    (action === 'create' || from !== to && !!funding(from));
  function submit() {
    if (!valid) return;
    const plan = JSON.stringify([action, from, to, amount]);
    const operation = pending.current?.plan === plan ? pending.current.operation : crypto.randomUUID();
    pending.current = { plan, operation };
    const body = { version: 1, operation, expectedVersion: state.head, action,
      ...(action === 'reverse' ? { sourceVersion: state.head } : { to, amount, ...(action === 'transfer' ? { from } : {}) }) };
    void request.run(send => send(route, raw => {
      const r = record(raw);
      const recorded = effects(r.effects, state.eligible);
      if (!sameId(r.operation, operation) || !sameId(r.actor, actor) || r.action !== action || r.version !== state.head + 1 ||
          r.sourceVersion !== (action === 'reverse' ? state.head : null)) throw invalid();
      const expected = action === 'reverse' ? state.reversible!.map(row => [row.workspace, micro(row.before) - micro(row.after)] as const)
        : action === 'transfer' ? [[from, -micro(amount)], [to, micro(amount)]] as const : [[to, micro(amount)]] as const;
      if (recorded.length !== expected.length || !expected.every(([workspace, delta]) =>
        recorded.some(row => sameId(row.workspace, workspace) &&
          micro(row.before) === micro(funding(workspace)?.ceiling ?? '0') && micro(row.after) - micro(row.before) === delta))) throw invalid();
      return r.version;
    }, { method: 'POST', body }));
  }
  return <>
    <label>Allocation action<select value={action} onChange={e => { setAction(e.target.value); setTo(''); }}>
      <option value="create">Create workspace allocation</option><option value="transfer">Transfer allocation capacity</option>
      <option value="reverse">Reverse latest change</option>
    </select></label>
    {action === 'transfer' && <label>Source workspace<select value={from} onChange={e => setFrom(e.target.value)}>
      <option value="">Select a workspace</option>
      {state.allocations.map(item => <option key={item.workspace}>{item.workspace}</option>)}
    </select></label>}
    {action !== 'reverse' && <>
      <label>Destination workspace<select value={to} onChange={e => setTo(e.target.value)}>
        <option value="">Select a workspace</option>{choices.map(workspace => <option key={workspace}>{workspace}</option>)}
      </select></label>
      <label>Amount in USD<input inputMode="decimal" value={amount} maxLength={31} onChange={e => setAmount(e.target.value)}/></label>
    </>}
    <Confirm label="Apply funding allocation" disabled={request.busy || !valid} action={submit}>
      {action === 'reverse' ? <p>Reverse allocation version {state.head}.</p> : <Facts data={{ to, amount, ...(action === 'transfer' ? { from } : {}) }}/>}
    </Confirm>
    <Feedback error={request.error} pending={request.busy}/>
  </>;
}

export function InstallationFundingAllocations({ manage, actor }: { manage: boolean; actor: string }) {
  const [resource, setResource] = useState('metered');
  const route = prefix + resource;
  const view = useRead(route, raw => allocationPage(raw, resource));
  const state = view.error ? undefined : view.data;
  return <Panel title="Workspace funding allocations">
    <label>Funding instrument<select value={resource} onChange={e => setResource(e.target.value)}>
      <option value="metered">Metered USD</option><option value="prepaid">Prepaid USD</option>
    </select></label>
    <Feedback error={view.error} pending={view.isPending}/>
    {state && <>
      <Facts data={{ poolCeilingUsd: state.ceiling, allocationVersion: state.head, asOfUtc: state.asOfUtc }}/>
      <Table caption="Current workspace allocations in USD" data={state.allocations}
        columns={keyColumns('workspace','ceiling','consumed','held')}/>
      {manage && <AllocationActions key={route + state.head} route={route} state={state} actor={actor}/>}
    </>}
  </Panel>;
}
