import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ApiError, digest, id, metric, object, query, record, rows, sameId, text, uuid, version, type Row } from '../api';
import { Link } from '../app';
import { href } from '../routes';
import { useAction, useRead, useScope, useWorkspace } from '../session';
import { Facts, Feedback, Panel, Series, Table } from '../ui';
import { safeRows } from './data';

export function weeks(selected: string): string[] {
  const value = Date.parse(selected + 'T00:00:00Z');
  if (!/^\d{4}-\d{2}-\d{2}$/.test(selected) || !Number.isFinite(value) ||
    new Date(value).toISOString().slice(0,10) !== selected || new Date(value).getUTCDay() !== 1) return [];
  return [3,2,1,0].map(offset => new Date(value - offset * 7 * 86_400_000).toISOString().slice(0,10));
}
function currentMonday() {
  const now = new Date();
  now.setUTCDate(now.getUTCDate() - (now.getUTCDay() + 6) % 7);
  return now.toISOString().slice(0,10);
}
export function reportEnvelope(value: unknown, workspace: string, scope: string, week: string, subject?: string) {
  const envelope = record(value);
  if (envelope.scope !== scope || !['current','frozen','suppressed'].includes(text(envelope.state)) ||
    scope === 'aggregate' && envelope.subject !== null || scope !== 'aggregate' && !sameId(envelope.subject, subject))
    throw new ApiError(0, 'Weekly report authorization scope could not be verified.');
  if (envelope.state === 'suppressed') {
    if (envelope.report !== null) throw new ApiError(0, 'Invalid suppressed report envelope.');
    return { state: 'suppressed', report: null, week, scope };
  }
  const report = record(envelope.report);
  const start = Date.parse(week + 'T00:00:00Z');
  if (!sameId(report.workspace, workspace) || Date.parse(text(report.fromUtc)) !== start || Date.parse(text(report.toUtc)) !== start + 7 * 86_400_000 ||
    !Array.isArray(report.suggestions) || report.suggestions.length > 5)
    throw new ApiError(0, 'Weekly report data does not match the selected scope or interval.');
  return { state: text(envelope.state), report, week, scope };
}
type ReportSelection = { week: string; kind: string; member: string };

function useWeeklyReport(week: string | undefined, submitted: ReportSelection | undefined, base: string,
  workspace: string, principal: string | undefined, scope: ReturnType<typeof useScope>) {
  const path = week && submitted ? base + '/reports/' +
    (submitted.kind === 'member' ? 'members/' + id(submitted.member) : submitted.kind) + query({ week }) : null;
  return useQuery({
    queryKey: [scope.generation, path], enabled: path !== null,
    queryFn: ({ signal }) => scope.request(path!, value => reportEnvelope(value, workspace, submitted!.kind,
      week!, submitted!.kind === 'member' ? submitted!.member : principal), { signal }),
  });
}

export function WeeklyReports({ workspace, principal, admin = false }: { workspace: string; principal?: string; admin?: boolean }) {
  const base = useWorkspace();
  const scope = useScope();
  const [selection,setSelection] = useState(currentMonday);
  const [kind,setKind] = useState(admin ? 'aggregate' : 'self');
  const [member,setMember] = useState('');
  const [submitted,setSubmitted] = useState<ReportSelection>();
  const [costWeek,setCostWeek] = useState('');
  const members = useRead(admin && kind === 'member' ? base + '/members?limit=50' : null, rows);
  const intervals = submitted ? weeks(submitted.week) : [];
  // Report history has four fixed intervals, so it can share the single-query observer.
  const reportQueries = [
    useWeeklyReport(intervals[0], submitted, base, workspace, principal, scope),
    useWeeklyReport(intervals[1], submitted, base, workspace, principal, scope),
    useWeeklyReport(intervals[2], submitted, base, workspace, principal, scope),
    useWeeklyReport(intervals[3], submitted, base, workspace, principal, scope),
  ].slice(0, intervals.length);
  const cost = useRead(costWeek ? base + '/reports/self/financial' + query({ week: costWeek }) : null, record);
  const error = reportQueries.find(result => result.error)?.error;
  const pending = reportQueries.some(result => result.isPending);
  const data = !error && !pending ? reportQueries.flatMap(result => result.data ? [result.data] : []) : [];
  function reset() { setSubmitted(undefined); setCostWeek(''); }
  const charts = submitted?.kind === 'aggregate' ? [
    ['Weekly adoption','active humans','adoption','activeHumans'], ['Weekly repeat use','returning humans','adoption','repeatActiveHumans'],
  ] : [['Weekly accepted outcomes','accepted tasks','outcomes','accepted'], ['Weekly tokens per accepted task','tokens per accepted task','metering','tokensPerAcceptedTask']];
  return <><Panel title="Reviewed outcomes and adoption">
    <form className="filters" onSubmit={event => {
      event.preventDefault();
      if (weeks(selection).length && (kind !== 'member' || uuid(member))) { setCostWeek(''); setSubmitted({ week: selection, kind, member }); }
    }}>
      <label>Week starting Monday (UTC)<input type="date" value={selection} onChange={event => { setSelection(event.target.value); reset(); }} required/></label>
      <label>Report scope<select value={kind} onChange={event => { setKind(event.target.value); reset(); }}>
        <option value="self">My work</option><option value="aggregate">Workspace aggregate with reporting grant</option><option value="member">Authorized named review</option>
      </select></label>
      {kind === 'member' && <label>Named member ID<input list={admin ? 'named-report-members' : undefined} value={member} maxLength={36}
        onChange={event => { setMember(event.target.value); reset(); }}/>
        {admin && <datalist id="named-report-members">{safeRows(members.error ? null : members.data).map(row =>
          uuid(row.principal) && <option key={row.principal} value={row.principal}/>)}</datalist>}</label>}
      <button className="primary" disabled={!weeks(selection).length || (kind === 'member' && !uuid(member))}>View weekly reports</button>
      {!admin && <button type="button" disabled={!weeks(selection).length} onClick={() => { setSubmitted(undefined); setCostWeek(selection); }}>My cost per accepted task</button>}
    </form>
    <Feedback error={error} pending={pending}/>
    {costWeek && <><Feedback error={cost.error} pending={cost.isPending}/>{!cost.error && cost.data && <Facts data={cost.data}/>}</>}
    {data.length > 0 && <Table caption="Reporting interval, freshness and coverage" data={data.map(item => ({
      week: item.week, state: item.state, scope: item.scope, fromUtc: item.report?.fromUtc ?? null, toUtc: item.report?.toUtc ?? null,
      asOfUtc: item.report?.asOfUtc ?? null, watermarkUtc: item.report?.watermarkUtc ?? null, coverage: item.report?.coverage ?? null,
    }))}/>}</Panel>
    {data.length > 0 && <div className="grid">{charts.map(([title, unit, section, field]) =>
      <Series key={title} title={title!} unit={unit!} points={data.map(item => {
        const value = metric(object(item.report?.[section!])?.[field!]);
        return { label: item.week, value, state: item.state === 'suppressed' ? 'Suppressed' :
          value === null ? 'Unavailable · incomplete evidence' : item.state };
      })}/>)}</div>}
    {data.map(item => item.report && <Panel key={item.week} title={'Week of ' + item.week}>
      <Facts data={item.report} fields={Object.keys(item.report).filter(key => !['tasks','suggestions'].includes(key))}/>
      <details><summary>Suggested follow-up and evidence</summary><Table caption="Suggested follow-up" data={safeRows(item.report.suggestions)}/></details>
      {safeRows(item.report.tasks).map(row => uuid(row.task) && <p key={row.task}><Link to={href('user',workspace,'tasks',row.task)}>Inspect task {row.task.slice(0,8)}</Link></p>)}
    </Panel>)}
  </>;
}
export function OutcomeEditor({ task }: { task: string }) {
  const [show,setShow] = useState(false);
  const path = useWorkspace() + '/reports/tasks/' + id(task);
  const result = useRead(show ? path : null, value => {
    const data = record(value);
    if (!version(data.revision) || !rows(data.runs).every(run => uuid(run.run) && !!text(run.taskRevision) &&
      (run.candidateDigest == null || digest(run.candidateDigest)) && (run.reportDigest == null || digest(run.reportDigest)))) throw new ApiError(0, 'Reviewed outcome metadata is invalid.');
    rows(data.outcomes);
    return data;
  });
  return <Panel title="Reviewed outcome"><p>Confirm a human-reviewed outcome or correct an earlier decision for the exact run.</p>
    <button type="button" onClick={() => { if (show) void result.refetch(); else setShow(true); }}>Load outcome history</button>
    {show && <Feedback error={result.error} pending={result.isPending}/>}
    {show && !result.error && result.data && <OutcomeForm key={String(result.data.revision)} data={result.data} path={path}/>}
  </Panel>;
}
function OutcomeForm({ data,path }: { data: Row; path: string }) {
  const [run,setRun] = useState('');
  const [prior,setPrior] = useState('');
  const [rework,setRework] = useState(false);
  const [confirmed,setConfirmed] = useState(false);
  const [attempted,setAttempted] = useState(false);
  const result = useAction<Row>(true);
  const runs = rows(data.runs);
  const previous = rows(data.outcomes);
  const selected = runs.find(row => row.run === run);
  return <><Table caption="Current outcomes" data={previous}/>
    <form className="stack narrow" onSubmit={event => {
      event.preventDefault();
      if (!selected || !confirmed || attempted) return;
      const disposition = String(new FormData(event.currentTarget).get('disposition'));
      if (!['Accepted','Rejected','Cancelled'].includes(disposition)) return;
      setAttempted(true);
      void result.run(request => request(path + '/outcomes', record, { method: 'POST', body: {
        operation: crypto.randomUUID(), expectedRevision: data.revision!, run,
        candidateDigest: selected.candidateDigest ?? null, reportDigest: selected.reportDigest ?? null,
        disposition, supersedes: prior || null, materialRework: rework,
      } }));
    }}>
      <label>Reviewed run<select required value={run} onChange={event => { setRun(event.target.value); setPrior(''); setConfirmed(false); setRework(false); }}><option value="">Select exact run</option>
        {runs.map(item => <option key={text(item.run)} value={text(item.run)}>{String(item.mode)} · {String(item.taskRevision)} · {text(item.run).slice(0,8)}</option>)}</select></label>
      {selected && <Facts data={selected}/>}
      <label>Earlier outcome to supersede<select value={prior} onChange={event => {
        setPrior(event.target.value); setRework(previous.find(item => item.operation === event.target.value)?.materialRework === true); setConfirmed(false);
      }}><option value="">Record a new outcome</option>{previous.filter(item => item.run === run && uuid(item.operation)).map(item =>
        <option key={text(item.operation)} value={text(item.operation)}>{String(item.disposition)} · {text(item.operation).slice(0,8)}</option>)}</select></label>
      <label>Disposition<select name="disposition" onChange={() => setConfirmed(false)} required><option value="">Choose disposition</option><option>Accepted</option><option>Rejected</option><option>Cancelled</option></select></label>
      <label className="checkbox"><input type="checkbox" checked={rework} onChange={event => { setRework(event.target.checked); setConfirmed(false); }}/> Material rework</label>
      <label className="checkbox"><input type="checkbox" checked={confirmed} onChange={event => setConfirmed(event.target.checked)}/> I reviewed this exact run and outcome.</label>
      <button className="primary" disabled={!selected || !confirmed || attempted}>Record reviewed outcome</button>
    </form>
    <Feedback error={result.error} pending={result.busy}/>{result.result && <Facts data={result.result}/>}
  </>;
}
