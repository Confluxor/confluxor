import { useState } from 'react';
import { ApiError, id, query, record, rows, sameId, uuid } from '../api';
import { useRead } from '../session';
import { Feedback, Panel, Table } from '../ui';

const pageSize = 50;
const resources = new Set(['MonetarySpend','PrepaidDebit','UsageCredits','SubscriptionPercent']);
const invalid = () => new ApiError(0,'Global financial account evidence could not be verified.');
const utc = (value:unknown): value is string => typeof value === 'string' && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(value) && Number.isFinite(Date.parse(value));
const decimal = (value:unknown): value is string => typeof value === 'string' && /^\d{1,29}(?:\.\d{1,28})?$/.test(value);

export function financePage(value:unknown, after?:string) {
  const page = record(value);
  const selected = rows(page.accounts);
  if (!utc(page.observedAtUtc) || selected.length > pageSize) throw invalid();
  let last = after ?? '';
  const accounts = selected.map(account => {
    const {resource,currency,quotaWindow,ceiling,consumed,reserved,startsAt,endsAt} = account;
    if (!uuid(account.id) || id(account.id) <= last || typeof resource !== 'string' || !resources.has(resource) ||
        !(currency === null || typeof currency === 'string' && /^[A-Z]{3}$/.test(currency)) ||
        !(quotaWindow === null || typeof quotaWindow === 'string' && quotaWindow.trim()) ||
        ((resource === 'MonetarySpend' || resource === 'PrepaidDebit') !== (currency !== null)) ||
        ((resource === 'SubscriptionPercent') !== (quotaWindow !== null)) ||
        !decimal(ceiling) || !decimal(consumed) || !decimal(reserved) ||
        !(startsAt === null || utc(startsAt)) || !(endsAt === null || utc(endsAt)) || (startsAt === null) !== (endsAt === null)) throw invalid();
    last = id(account.id);
    return {id:last,resource,currency,quotaWindow,ceiling,consumed,reserved,startsAt,endsAt};
  });
  if (page.nextAfter !== null && (!accounts.length || !sameId(page.nextAfter,last))) throw invalid();
  return {accounts,nextAfter:page.nextAfter === null ? null : last,observedAtUtc:page.observedAtUtc};
}

export function InstallationFinance() {
  const [cursors,setCursors] = useState<string[]>([]);
  const after = cursors.at(-1);
  const view = useRead('/api/v1/platform/finance'+query({limit:pageSize,after}),value => financePage(value,after));
  if (view.error instanceof ApiError && [401,403,404].includes(view.error.status)) return null;
  const page = view.error ? undefined : view.data;
  const next = page?.nextAfter;
  return <Panel title="Global financial accounts" actions={<button type="button" onClick={() => void view.refetch()}>Refresh financial accounts</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {page && <>{page.accounts.length ? <Table caption="Global capacity accounts" data={page.accounts} columns={[
      {key:'id',title:'Account'}, {key:'resource',title:'Resource unit'}, {key:'currency'}, {key:'quotaWindow'},
      {key:'ceiling'}, {key:'consumed'}, {key:'reserved'}, {key:'startsAt'}, {key:'endsAt'},
    ]}/> : <p>No global accounts observed on this page.</p>}
      <p className="meta">Observed at <time dateTime={page.observedAtUtc}>{page.observedAtUtc}</time></p></>}
    <div className="actions">
      <button type="button" disabled={!cursors.length} onClick={() => setCursors(cursors.slice(0,-1))}>Previous accounts</button>
      <button type="button" disabled={!next} onClick={() => { if (next) setCursors([...cursors,next]); }}>More accounts</button>
    </div>
  </Panel>;
}
