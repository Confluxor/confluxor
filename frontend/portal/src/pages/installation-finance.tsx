import { useState } from 'react';
import { accessDenied, utcTimestamp, ApiError, id, query, record, rows, sameId, uuid, version } from '../api';
import { useRead } from '../session';
import { Feedback, Panel, Table } from '../ui';

import { FundingCeiling, type ManagedAccount } from './funding-ceiling';

const pageSize = 50;
const resources = new Set(['MonetarySpend','PrepaidDebit','UsageCredits','SubscriptionPercent']);
const invalid = () => new ApiError(0,'Global financial account evidence could not be verified.');
const decimal = (value:unknown): value is string => typeof value === 'string' && /^\d{1,29}(?:\.\d{1,28})?$/.test(value);

export function financePage(value:unknown, after?:string) {
  const page = record(value);
  const selected = rows(page.accounts);
  if (!utcTimestamp(page.observedAtUtc) || selected.length > pageSize) throw invalid();
  let last = after ?? '';
  const accounts = selected.map(account => {
    const {resource,currency,quotaWindow,ceiling,consumed,reserved,startsAt,endsAt} = account;
    if (!uuid(account.id) || id(account.id) <= last || typeof resource !== 'string' || !resources.has(resource) ||
        !(currency === null || typeof currency === 'string' && /^[A-Z]{3}$/.test(currency)) ||
        !(quotaWindow === null || typeof quotaWindow === 'string' && quotaWindow.trim()) ||
        ((resource === 'MonetarySpend' || resource === 'PrepaidDebit') !== (currency !== null)) ||
        ((resource === 'SubscriptionPercent') !== (quotaWindow !== null)) ||
        !decimal(ceiling) || !decimal(consumed) || !decimal(reserved) ||
        !(startsAt === null || utcTimestamp(startsAt)) || !(endsAt === null || utcTimestamp(endsAt)) || (startsAt === null) !== (endsAt === null)) throw invalid();
    last = id(account.id);
    const baseline={id:last,resource,currency,quotaWindow,ceiling,consumed,reserved,startsAt,endsAt};
    if (account.managed===undefined && account.version===undefined && account.declaredCeiling===undefined) return baseline;
    if (typeof account.managed!=='boolean' || !version(account.version) || !decimal(account.declaredCeiling) ||
        account.managed && (currency!=='USD' || !['MonetarySpend','PrepaidDebit'].includes(resource))) throw invalid();
    return {...baseline,version:account.version,managed:account.managed,declaredCeiling:account.declaredCeiling};
  });
  if (page.nextAfter !== null && (!accounts.length || !sameId(page.nextAfter,last))) throw invalid();
  return {accounts,nextAfter:page.nextAfter === null ? null : last,observedAtUtc:page.observedAtUtc};
}

export function InstallationFinance({canManage=false}:{canManage?:boolean}) {
  const [cursors,setCursors] = useState<string[]>([]);
  const after = cursors.at(-1);
  const view = useRead('/api/v1/platform/finance'+query({limit:pageSize,after}),value => financePage(value,after));
  if (accessDenied(view.error)) return null;
  const page = view.error ? undefined : view.data;
  const next = page?.nextAfter;
  return <><Panel title="Global financial accounts" actions={<button type="button" onClick={() => void view.refetch()}>Refresh financial accounts</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {page && <>{page.accounts.length ? <Table caption="Global capacity accounts" data={page.accounts} columns={[
      {key:'id',title:'Account'}, {key:'resource',title:'Resource unit'}, {key:'currency'}, {key:'quotaWindow'},
      {key:'declaredCeiling',title:'Declared ceiling'}, {key:'ceiling',title:'Effective ceiling'}, {key:'version'}, {key:'consumed'}, {key:'reserved'}, {key:'startsAt'}, {key:'endsAt'},
    ]}/> : <p>No global accounts observed on this page.</p>}
      <p className="meta">Observed at <time dateTime={page.observedAtUtc}>{page.observedAtUtc}</time></p></>}
    {canManage && !view.isFetching && page?.accounts.map(account=>'managed' in account && account.managed ?
      <FundingCeiling key={account.id+'-'+account.version} account={account as ManagedAccount}/> : null)}
    <div className="actions">
      <button type="button" disabled={!cursors.length} onClick={() => setCursors(cursors.slice(0,-1))}>Previous accounts</button>
      <button type="button" disabled={!next} onClick={() => { if (next) setCursors([...cursors,next]); }}>More accounts</button>
    </div>
  </Panel><PersonalBuildCapacity/></>;
}

function personalCapacityPage(value:unknown) {
  const page = record(value);
  const accounts = rows(page.accounts);
  const quantity = (amount:unknown): amount is number => typeof amount === 'number' && Number.isSafeInteger(amount) && amount >= 0;
  const providerId = (id:unknown): id is string => typeof id === 'string' && /^[A-Za-z0-9][A-Za-z0-9_./:-]{0,127}$/.test(id);
  const bad = () => new ApiError(0,'Personal Build capacity evidence could not be verified.');
  if (page.version !== 1 || typeof page.hasMore !== 'boolean' || accounts.length > 100) throw bad();
  const verified = accounts.map(row => {
    const {scope,provider,resource,capacity,confirmedConsumed,assumedCeilingExposure,effectiveCommitted,reserved,unknownActualUsageCount} = row;
    if (!(scope === 'Global' && provider === null || scope === 'Provider' && providerId(provider)) ||
        !(resource === 'OutputTokens' || resource === 'ConcurrentExecutions') ||
        !quantity(capacity) || !quantity(confirmedConsumed) || !quantity(assumedCeilingExposure) ||
        !quantity(effectiveCommitted) || effectiveCommitted !== confirmedConsumed + assumedCeilingExposure ||
        !quantity(reserved) || !quantity(unknownActualUsageCount)) throw bad();
    return {scope,provider,resource,capacity,confirmedConsumed,assumedCeilingExposure,effectiveCommitted,reserved,unknownActualUsageCount};
  });
  if (page.configuredOutputOverlay == null) return {accounts:verified,hasMore:page.hasMore};
  const {provider,originalOutputTokens,configuredOutputTokens,maximumResponseTokens} = record(page.configuredOutputOverlay);
  if (!providerId(provider) || !quantity(originalOutputTokens) || !quantity(configuredOutputTokens) ||
      configuredOutputTokens <= originalOutputTokens || !quantity(maximumResponseTokens) ||
      maximumResponseTokens === 0 || maximumResponseTokens > configuredOutputTokens) throw bad();
  return {accounts:verified,hasMore:page.hasMore,overlay:{provider,originalOutputTokens,configuredOutputTokens,maximumResponseTokens}};
}

function PersonalBuildCapacity() {
  const [visible,setVisible] = useState(false);
  const view = useRead(visible ? '/api/v1/platform/finance/personal-capacity' : null,personalCapacityPage);
  if (!visible) return <button type="button" onClick={() => setVisible(true)}>Read personal Build capacity</button>;
  const page = view.error ? undefined : view.data;
  return <Panel title="Personal Build capacity"
    actions={<button type="button" onClick={() => void view.refetch()}>Refresh personal Build capacity</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {page && <>
      <Table caption="Personal Build capacity accounts" data={page.accounts} columns={[
        {key:'scope'}, {key:'provider'}, {key:'resource',title:'Resource unit'}, {key:'capacity',title:'Declared capacity'},
        {key:'confirmedConsumed',title:'Confirmed consumption'}, {key:'assumedCeilingExposure',title:'Assumed ceiling exposure'},
        {key:'effectiveCommitted',title:'Effective commitment'}, {key:'reserved',title:'Held reservations'},
        {key:'unknownActualUsageCount',title:'Attempts with unknown usage'},
      ]}/>
      {page.hasMore && <p>Only the first 100 accounts are shown.</p>}
      {page.overlay && <Table caption="Configured output overlay" data={[page.overlay]} columns={[
        {key:'provider'}, {key:'originalOutputTokens',title:'Baseline output tokens'},
        {key:'configuredOutputTokens',title:'Configured output tokens'}, {key:'maximumResponseTokens',title:'Maximum response tokens'},
      ]}/>}
    </>}
  </Panel>;
}
