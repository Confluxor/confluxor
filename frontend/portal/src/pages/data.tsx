import { useState, type ReactNode } from 'react';
import { ApiError, metric, object, query, record, rows, sameId, text, type Row } from '../api';
import { useRead, useScope, useWorkspace } from '../session';
import { display, Facts, Feedback, Panel, Series, Table, type Column } from '../ui';

export const acknowledged = (value: unknown) => value == null ? null : record(value);
export const safeRows = (data: unknown) => Array.isArray(data) ? rows(data) : [];
export const statusName = (row: Row) => text(row.state) || text(object(row.issue)?.status) || display(row.status);
export const taskName = (row: Row) => text(object(row.issue)?.title) || text(row.title) || 'Task ' + text(row.id).slice(0, 8);
export const taskKey = (row: Row) => text(object(row.issue)?.key) || text(row.id).slice(0, 8);

export function Paged({ path, title, columns, action, cursor, filter, limit = 50, extra }: {
  path: string; title: string; columns: Column[]; action?: (row: Row) => ReactNode;
  cursor: (row: Row) => Record<string, string | number | undefined>;
  filter?: (row: Row) => string; limit?: number; extra?: Record<string, string | number | undefined>;
}) {
  const [pages, setPages] = useState<Record<string, string | number | undefined>[]>([{}]);
  const [search, setSearch] = useState('');
  const [state, setState] = useState('');
  const result = useRead(path + query({ ...extra, limit, ...pages.at(-1) }), rows);
  const data = result.error ? [] : result.data;
  const states = [...new Set((data ?? []).map(statusName).filter(value => value !== 'Unavailable'))];
  const visible = (data ?? []).filter(row => (!state || statusName(row) === state) &&
    (!search || (filter?.(row) ?? display(row)).toLowerCase().includes(search.toLowerCase())));
  const next = data?.length === limit ? data.at(-1) : undefined;
  return <Panel title={title} actions={<button type="button" onClick={() => void result.refetch()}>Refresh</button>}>
    <div className="filters"><label>Search this page<input type="search" value={search} onChange={event => setSearch(event.target.value)} /></label>
      {states.length > 0 && <label>Status<select value={state} onChange={event => setState(event.target.value)}><option value="">All statuses</option>
        {states.map(item => <option key={item}>{item}</option>)}</select></label>}</div>
    <Feedback error={result.error} pending={result.isPending}/>
    {data && <><Table caption={title} data={visible} columns={columns} actions={action}/>
      <div className="actions"><span className="meta">Page {pages.length} · {visible.length} of {data.length} records shown</span>
        <button type="button" disabled={pages.length < 2} onClick={() => { setPages(pages.slice(0, -1)); setState(''); }}>Previous page</button>
        <button type="button" disabled={!next || !Object.values(cursor(next)).every(Boolean)} onClick={() => { if (next) setPages([...pages, cursor(next)]); setState(''); }}>Next page</button></div></>}
  </Panel>;
}
export const cursorBy = (key: string) => (row: Row) => ({ after: text(row[key]) });
export const keyColumns = (...keys: string[]): Column[] => keys.map(key => ({ key }));

export function RecordPanel({ path, title, fields }: { path: string; title: string; fields?: string[] }) {
  const result = useRead(path, record);
  return <Panel title={title} actions={<button type="button" onClick={() => void result.refetch()}>Refresh</button>}><Feedback error={result.error} pending={result.isPending}/>
    {!result.error && result.data && <Facts data={result.data} fields={fields}/>}</Panel>;
}

export function defaultDates(days = 7) {
  const until = new Date();
  until.setUTCDate(until.getUTCDate() + 1);
  const from = new Date(until);
  from.setUTCDate(from.getUTCDate() - days);
  return { from: from.toISOString().slice(0, 10), until: until.toISOString().slice(0, 10) };
}
export function validWindow(from: string, until: string, max = 31) {
  const date = (value: string) => {
    if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return NaN;
    const stamp = Date.parse(value + 'T00:00:00Z');
    return Number.isFinite(stamp) && new Date(stamp).toISOString().slice(0, 10) === value ? stamp : NaN;
  };
  const duration = date(until) - date(from);
  return duration > 0 && duration <= max * 86_400_000;
}
export type Dates = ReturnType<typeof defaultDates>;
export function DateWindow({ onApply, initial, children }: { onApply: (dates: Dates) => void; initial?: Dates; children?: ReactNode }) {
  const [draft, setDraft] = useState(initial ?? defaultDates());
  const valid = validWindow(draft.from, draft.until);
  return <form className="filters date-window" onSubmit={event => { event.preventDefault(); if (valid) onApply(draft); }}>
    <label>From (UTC)<input type="date" value={draft.from} onChange={event => setDraft({ ...draft, from: event.target.value })} required/></label>
    <label>Until, exclusive (UTC)<input type="date" value={draft.until} onChange={event => setDraft({ ...draft, until: event.target.value })} required/></label>
    {children}<button className="primary" disabled={!valid}>Apply range</button>
    {!valid && <p role="status">Choose an increasing UTC range of up to 31 days.</p>}
  </form>;
}
export function operational(value: unknown, workspace: string, view: string, dates: Dates) {
  const data = record(value);
  if (data.version !== 1 || !sameId(data.workspace, workspace) || data.view !== view || data.data == null ||
    text(data.fromUtc).slice(0, 10) !== dates.from || text(data.untilUtc).slice(0, 10) !== dates.until) {
    throw new ApiError(0, 'Report scope or version does not match the selected range.');
  }
  return data;
}
export function useOperational(view: string, dates: Dates, filters?: Record<string, string | undefined>, enabled = true) {
  const { workspace } = useScope();
  const base = useWorkspace();
  return useRead(enabled ? base + '/observability/' + view + query({ ...dates, ...filters }) : null, value => operational(value, workspace, view, dates));
}
export function Provenance({ data }: { data: Row }) {
  return <p className="meta" role="status">Source {display(data.source)} · {display(data.fromUtc)} to {display(data.untilUtc)} · Published {display(data.asOfUtc)} · {display(data.coverage)}</p>;
}
export function ViewSeries({ title, unit, data, dateKey, valueKey }: { title: string; unit: string; data: Row[]; dateKey: string; valueKey: string }) {
  return <Series title={title} unit={unit} points={data.map(item => ({
    label: text(item[dateKey]), value: item.suppressed === true ? null : metric(item[valueKey]),
    state: item.suppressed === true ? 'Suppressed' : undefined,
  }))}/>;
}
export function operationalSections(data: Row, keys: string[]) {
  return keys.map(key => ({ key, value: data[key], title: key.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/^./, c => c.toUpperCase()) }));
}
export function DetailsSections({ data, keys }: { data: Row; keys: string[] }) {
  return <>{operationalSections(data, keys).map(({ key, title, value }) =>
    <details key={key}><summary>{title}</summary>{Array.isArray(value) ? <Table caption={title} data={rows(value)} /> :
      object(value) ? <Facts data={record(value)} /> : <p>{display(value)}</p>}</details>)}</>;
}
