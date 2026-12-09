import { InstallationSettings } from './settings';
import { useState } from 'react';
import { id, object, query, record, rows, text, uuid, type Row } from '../api';
import { Link } from '../app';
import { href, type Route } from '../routes';
import { useAction, useRead, useScope, useWorkspace } from '../session';
import { Confirm, Facts, Feedback, Heading, MetricCards, Panel, Table } from '../ui';
import { acknowledged, DateWindow, defaultDates, DetailsSections, keyColumns, Provenance, safeRows, useOperational, ViewSeries } from './data';
import { TaskList } from './engineer';
import { Finance, monetary, Usage } from './financial';
import { Members } from './membership-admin';
import { WeeklyReports } from './reports';
import { Incidents, Policies, Recovery, Sources } from './workspace-operations';

function Overview({ workspace }: { workspace: string }) {
  const [dates,setDates] = useState(defaultDates);
  const base = useWorkspace();
  const execution = useOperational('execution', dates);
  const incidents = useRead(base + '/observability/incidents', rows);
  const envelope = execution.error ? undefined : execution.data;
  const data = object(envelope?.data);
  return <><Heading title="Workspace overview" description="Execution, operational policy and current workload in this workspace."/>
    <Panel title="Execution reporting window"><DateWindow onApply={setDates}/><Feedback error={execution.error} pending={execution.isPending}/>
      {envelope && <Provenance data={envelope}/>}</Panel>
    <MetricCards entries={[
      { name: 'Workflows admitted', value: data?.workflows, unit: 'parent runs' },
      { name: 'Eligible queue', value: data?.eligibleQueuedJobs, unit: 'jobs' },
      { name: 'Pending clarification', value: data?.pendingClarification, unit: 'jobs' },
      { name: 'Unresolved effects', value: data?.unresolvedEffects, unit: 'jobs' },
    ]}/>
    <div className="grid">
      <ViewSeries title="Admissions by day" unit="workflow admissions" data={safeRows(data?.admissionsByUtcDay)} dateKey="day" valueKey="admissions"/>
      <Panel title="Workflow states" actions={<Link to={href('admin',workspace,'backlog')}>Open team backlog</Link>}>
        {data ? <Table caption="Parent workflow states" data={safeRows(data.workflowStates)}/> : <Feedback empty="Workflow states unavailable."/>}</Panel>
    </div>
    {data && <Panel title="Execution coverage and detail"><Facts data={data} fields={['cohort','terminalCoverage','activeLeases','oldestEligibleUtc','additionalClaims','cancellations']}/>
      <DetailsSections data={data} keys={['retainedTerminalWorkflowsByUtcDay']}/></Panel>}
    <Panel title="Recent incident states" actions={<Link to={href('admin',workspace,'incidents')}>Inspect incidents</Link>}>
      <Feedback error={incidents.error} pending={incidents.isPending}/>
      {!incidents.error && incidents.data && <Table caption="Retained workspace incident states" data={incidents.data.slice(0,5)} columns={keyColumns('rule','state','severity','evaluatedAt')}/>}</Panel>
    <div className="link-grid">{[['finance','Budgets and usage'],['providers','Comparable model cohorts'],['quality','Quality and adoption'],['recovery','Unresolved effects']].map(([page, title]) =>
      <Link key={page} className="tile-link" to={href('admin',workspace,page!)}>{title}</Link>)}</div></>;
}
function Comparisons() {
  const [dates,setDates] = useState(defaultDates);
  const [draft,setDraft] = useState('');
  const [provider,setProvider] = useState('');
  const [cohort,setCohort] = useState('');
  const scope = useScope();
  const result = useOperational('providers', dates, { provider: provider || undefined });
  const envelope = result.error ? undefined : result.data;
  const data = safeRows(envelope?.data);
  const [after,setAfter] = useState<string>();
  const linked = useRead(cohort && /^[0-9a-f]{64}$/i.test(cohort) ? '/api/v1/workspaces/' + scope.workspace + '/observability/runs' + query({ ...dates, cohort, after }) : null, record);
  return <><Heading title="Provider and model comparisons" description="Compare only server-qualified cohorts with matching input and model revision evidence."/>
    <Panel title="Comparable model evidence"><DateWindow onApply={window => { setDates(window); setProvider(draft.trim()); setCohort(''); setAfter(undefined); }}>
      <label>Provider identity<input value={draft} onChange={event => setDraft(event.target.value)} maxLength={128}/></label></DateWindow>
      <Feedback error={result.error} pending={result.isPending}/>{envelope && <Provenance data={envelope}/>}
      {envelope && <Table caption="Comparable model cohorts" data={data}
        columns={keyColumns('cohort','provider','model','modelRevision','attempts','unknown','p50Ms','p95Ms','meanUsd','meanOutputTokens','verified','failedVerification')}
        actions={row => <button type="button" onClick={() => { setCohort(text(row.cohort)); setAfter(undefined); }}>Inspect my matching runs</button>}/>}
    </Panel>
    {cohort && <Panel title="My runs for the selected cohort"><Feedback error={linked.error} pending={linked.isPending}/>
      {!linked.error && linked.data && <><Table caption="My comparable executions" data={safeRows(linked.data.runs)} columns={keyColumns('mode','revision','state','enqueuedAt')}
        actions={row => uuid(row.task) && uuid(row.run) && <Link to={href('user',scope.workspace,'runs',row.task,row.run)}>Inspect run</Link>}/>
        <button type="button" disabled={!uuid(linked.data.nextAfter)} onClick={() => setAfter(text(linked.data?.nextAfter))}>Next matching runs</button></>}
    </Panel>}</>;
}
function Quality({ workspace, principal }: { workspace: string; principal?: string }) {
  const [dates,setDates] = useState(defaultDates);
  const result = useOperational('quality', dates);
  const envelope = result.error ? undefined : result.data;
  const data = object(envelope?.data);
  return <><Heading title="Engineering quality and adoption" description="Technical verification trends and separately recorded human review outcomes."/>
    <Panel title="Technical evidence window"><DateWindow onApply={setDates}/><Feedback error={result.error} pending={result.isPending}/>
      {envelope && <Provenance data={envelope}/>}</Panel>
    {data?.suppressed === true && <Feedback empty="Technical measures suppressed for this cohort."/>}
    {data?.suppressed === false && <>
      <ViewSeries title="Technical verification" unit="verified builds per UTC admission day" data={safeRows(data.trends)} dateKey="admissionDayUtc" valueKey="verified"/>
      <Panel title="Verification definitions and coverage">
        <Table caption="Technical measures with numerator, denominator and eligibility" data={safeRows(data.metrics)}/>
        <Table caption="Daily technical verification coverage" data={safeRows(data.trends).map(row => row.suppressed === true ?
          { admissionDayUtc: row.admissionDayUtc ?? null, suppressed: true } : row)}/>
      </Panel></>}
    <div className="link-grid"><Link className="tile-link" to={href('admin',workspace,'providers')}>Inspect comparable model cohorts</Link>
      <Link className="tile-link" to={href('admin',workspace,'incidents')}>Investigate drift incidents</Link></div>
    <WeeklyReports workspace={workspace} principal={principal} admin/>
  </>;
}
function Assignment({ task }: { task: string }) {
  const base = useWorkspace();
  const current = useRead(base + '/backlog/' + task, record);
  const members = useRead(base + '/members?limit=50', rows);
  const [owner,setOwner] = useState('');
  const [delegate,setDelegate] = useState('');
  const action = useAction<Row | null>();
  const [attempted,setAttempted] = useState('');
  const row = current.error ? undefined : current.data;
  const choices = safeRows(members.error ? null : members.data).filter(row => uuid(row.principal) && (row.status === 1 || row.status === 'Active'));
  return <Panel title="Assign owner and delegate"><Feedback error={current.error ?? members.error} pending={current.isPending || members.isPending}/>
    {row && <Facts data={row} fields={['id','source','revision','ownership','owner','delegate']}/>}
    <div className="filters">{[['Owner',owner,setOwner],['Delegate',delegate,setDelegate]].map(entry => {
      const [label,value,change] = entry as [string,string,(value: string) => void];
      return <label key={label}>{label}<select value={value} onChange={event => change(event.target.value)}><option value="">None</option>
        {choices.map(member => <option key={text(member.principal)}>{text(member.principal)}</option>)}</select></label>;
    })}
    <Confirm label="Apply assignment" disabled={!text(row?.revision) || action.busy || attempted === row?.revision || !!owner && owner === delegate} action={() => {
      const revision = text(row?.revision);
      setAttempted(revision);
      void action.run(request => request(base + '/backlog/' + task + '/assignment' + query({ revision, owner: owner || undefined, delegatePrincipal: delegate || undefined }), acknowledged, { method: 'PUT' }));
    }}><p>Apply the selected owner and delegate to source revision {text(row?.revision)}.</p></Confirm></div>
    <Feedback error={action.error} pending={action.busy}/>{action.result !== undefined && <p role="status">Assignment recorded.</p>}</Panel>;
}
type FundingIntent = {operation:string; parameters:string; confirmed:boolean};
const fundingIntents = new WeakMap<ReturnType<typeof useScope>,Map<string,FundingIntent>>();
function FundingAllowance() {
  const scope=useScope();
  const base = useWorkspace();
  const [funding,setFunding] = useState('MeteredMonetary');
  const [limit,setLimit] = useState('');
  const [opening,setOpening] = useState('0');
  const action = useAction<Row | null>();
  const allowance = monetary(limit);
  const consumed = monetary(opening);
  const key=JSON.stringify([base,funding,allowance,consumed]);
  const current=fundingIntents.get(scope)?.get(key);
  return <Panel title="Register a workspace funding allowance"><p>This operation creates one exact allowance. The Worker evaluates delegated authority and the financial limits.</p>
    <div className="filters"><label>Funding route<select value={funding} disabled={action.busy} onChange={event => {setFunding(event.target.value);action.clear();}}><option value="MeteredMonetary">Metered monetary</option><option value="PrepaidMonetaryCredit">Prepaid credit</option></select></label>
      <label>Limit in USD<input value={limit} maxLength={20} inputMode="decimal" disabled={action.busy} onChange={event => {setLimit(event.target.value);action.clear();}}/></label>
      <label>Opening consumption in USD<input value={opening} maxLength={20} inputMode="decimal" disabled={action.busy} onChange={event => {setOpening(event.target.value);action.clear();}}/></label>
      <Confirm label="Register funding allowance" disabled={current?.confirmed || action.busy || allowance === null || allowance > 1_000_000_000_000 || consumed === null || consumed > allowance} action={() => {
        void action.run(async request=>{
          let intents=fundingIntents.get(scope);
          if(!intents){intents=new Map();fundingIntents.set(scope,intents);}
          const intent=intents.get(key) ?? {operation:crypto.randomUUID(),parameters:query({funding,limitUsd:limit,openingConsumedUsd:opening}),confirmed:false};
          intents.set(key,intent);
          const reply=await request(base+'/funding-allowances/'+intent.operation+intent.parameters,acknowledged,{method:'PUT'});
          intent.confirmed=true;
          return reply;
        });
      }}><p>Register {funding} with a limit of {limit} USD and {opening} USD opening consumption.</p></Confirm></div>
    <Feedback error={action.error} pending={action.busy}/>{current && action.error && <p>Operation {current.operation}. Retry these values to reconcile the same allowance.</p>}
    {current?.confirmed && <p role="status">Workspace funding allowance recorded.</p>}</Panel>;
}
export default function Workspace({ route, principal }: { route: Route; principal?: string }) {
  const { workspace, page, args } = route;
  if (page === 'setup') return <InstallationSettings/>;
  if (page === 'overview') return <Overview workspace={workspace}/>;
  if (page === 'backlog') return <><Heading title="Team backlog" description="Source revisions, authority and recorded assignment."/>
    {uuid(args[0]) ? <><Link to={href('admin',workspace,'backlog')}>Back to backlog</Link><Assignment key={args[0]} task={id(args[0])}/></> :
      <TaskList workspace={workspace} admin/>}</>;
  if (page === 'members') return <><Heading title="Members and access" description="Manage current workspace membership, delegated roles and versioned credits."/><Members/></>;
  if (page === 'sources') return <><Heading title="Work sources" description="Inspect registered work sources and maintain verified mappings."/><Sources/></>;
  if (page === 'finance') return <><Heading title="Budgets and usage" description="Workspace-level authoritative financial evidence and delegated allowance management."/><Finance/><Usage/><FundingAllowance/></>;
  if (page === 'providers') return <Comparisons/>;
  if (page === 'quality') return <Quality workspace={workspace} principal={principal}/>;
  if (page === 'governance') return <><Heading title="Policies and audit" description="Versioned operational policy, baseline evidence and governance availability."/><Policies/></>;
  if (page === 'incidents') return <><Heading title="Workspace incidents" description="Investigate exact alert evidence, transitions and notification delivery."/><Incidents/></>;
  if (page === 'recovery') return <><Heading title="Workspace recovery" description="Investigate unresolved executions and apply existing, exact receipts."/><Recovery/></>;
  return <Heading title="Page unavailable"/>;
}
