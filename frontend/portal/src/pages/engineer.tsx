import { useState } from 'react';
import { ApiError, digest, id, object, query, record, rows, runPath, sameId, text, uuid, version, type Row } from '../api';
import { useAction, useRead, useWorkspace } from '../session';
import { Link, useNavigate } from '../app';
import { href, type Route } from '../routes';
import { Badge, Confirm, Facts, Feedback, Heading, MetricCards, Panel, Value } from '../ui';
import { acknowledged, cursorBy, DateWindow, defaultDates, keyColumns, Paged, RecordPanel, taskKey, taskName } from './data';
import { RunHistory } from './run-history';
import { PersonalIncidents } from './personal-incidents';
import { PersonalCases } from './personal-cases';
import { PersonalGovernance } from './personal-governance';
import { ExceptionHistory } from './exception-history';
import { PersonalProviderEvidence } from './personal-provider-evidence';
import { Investigation, StageGraph } from './execution';
import { CandidateReview } from './engineering-review';
import { Finance, Usage } from './financial';
import { OutcomeEditor, WeeklyReports } from './reports';
import { Projects } from './projects';
import { buildReview, EngineeringIntent } from './engineering-intent';

const link = (workspace: string, page: string, ...args: string[]) => href('user', workspace, page, ...args);
function useEngineeringFeatures() {
  const base = useWorkspace();
  return useRead(base + '/engineering-features', value => {
    const {workSources, telemetry} = record(value);
    if (typeof workSources !== 'boolean' || typeof telemetry !== 'boolean') throw new ApiError(0);
    return {workSources, telemetry};
  });
}

export const taskColumns = [
  { key: 'task', render: (row: Row) => <><strong>{taskKey(row)}</strong><br/><span>{taskName(row)}</span></> },
  { key: 'status', render: (row: Row) => <Badge value={object(row.issue)?.status ?? row.availability}/> },
  { key: 'revision' }, { key: 'ownership' },
];
function Overview({ workspace }: { workspace: string }) {
  const base = useWorkspace();
  const features = useEngineeringFeatures();
  const tasksDisabled = features.data?.workSources === false;
  const tasks = useRead(features.isPending || tasksDisabled ? null : base + '/backlog?limit=50', rows);
  const questions = useRead(base + '/questions?limit=50', rows);
  const runs = useRead(base + '/runs?limit=50', rows);
  const balance = useRead(base + '/balance', record);
  return <><Heading title="Engineering overview" description="Your assigned work, execution activity and outstanding clarification."/>
    <MetricCards entries={[
      ...(!tasksDisabled ? [{ name: 'Assigned and delegated', value: tasks.error ? null : tasks.data?.length, unit: 'records on first page' }] : []),
      { name: 'Recent runs', value: runs.error ? null : runs.data?.length, unit: 'records on first page' },
      { name: 'Open clarification', value: questions.error ? null : questions.data?.length, unit: 'records on first page' },
      { name: 'Available credit', value: balance.error ? null : object(balance.data?.balance)?.availableUsd, unit: 'USD' },
    ]}/>
    <div className="grid"><Panel title="Assigned work" actions={tasksDisabled ? undefined : <Link to={link(workspace,'tasks')}>View my work</Link>}>
      {tasksDisabled && <Feedback empty="Work-source integration is disabled for this installation."/>}
      {!tasksDisabled && <Feedback error={tasks.error} pending={tasks.isPending}/>}
      {!tasks.error && tasks.data?.slice(0, 5).map(task => uuid(task.id) && <p key={task.id}><Link to={link(workspace,'tasks',task.id)}>{taskKey(task)} · {taskName(task)}</Link></p>)}
      {!tasks.error && tasks.data?.length === 0 && <Feedback empty="No assigned work."/>}</Panel>
    <Panel title="Recent runs" actions={<Link to={link(workspace,'runs')}>View runs</Link>}>
      <Feedback error={runs.error} pending={runs.isPending}/>
      {!runs.error && runs.data?.slice(0, 5).map(run => uuid(run.id) && uuid(run.task) && <p key={run.id}><Link to={link(workspace,'runs',run.task,run.id)}>{String(run.mode)} · {run.id.slice(0, 8)}</Link> <Badge value={run.state}/></p>)}
      {!runs.error && runs.data?.length === 0 && <Feedback empty="No runs in this workspace."/>}</Panel></div>
    <div className="link-grid">{[['clarifications','Answer current questions'],['usage','Inspect usage and credits'],['quality','Review engineering outcomes'],['recovery','Recover a draft']].map(([page, title]) =>
      <Link key={page} className="tile-link" to={link(workspace, page!)}>{title}</Link>)}</div>
    <ExceptionHistory key={workspace} workspace={workspace}/>
  </>;
}
function Task({ workspace, task, principal }: { workspace: string; task: string; principal: string }) {
  const base = useWorkspace();
  const result = useRead(base + '/backlog/' + task, value => {
    const row = record(value);
    if (!sameId(row.id, task) || !text(row.revision)) throw new ApiError(0, 'Task identity or revision could not be verified.');
    return row;
  });
  const row = result.error ? undefined : result.data;
  const remoteBuildEligible = !!(row && object(row.issue) && sameId(object(row.source)?.workspace, workspace) &&
    uuid(row.owner) && (sameId(row.owner, principal) || sameId(row.delegate, principal)));
  return <><Heading title={row ? taskName(row) : 'Task detail'} description={row ? taskKey(row) + ' · Source revision ' + text(row.revision) : undefined}
    actions={<Link to={link(workspace,'tasks')}>Back to my work</Link>}/>
    <Feedback error={result.error} pending={result.isPending}/>
    {row && <>
      <Panel title="Source and ownership"><Facts data={{ task: task, revision: row.revision ?? null, source: row.source ?? null, ownership: row.ownership ?? null,
        owner: row.owner ?? null, delegate: row.delegate ?? null, status: object(row.issue)?.status ?? null }}/>
        <details open><summary>Source description and provenance</summary><div><Value value={object(row.issue)?.description??null}/></div>
          <Facts data={object(row.issue) ?? {}} fields={['key','url','updatedAt']}/></details></Panel>
      <StartRun key={text(row.revision)} workspace={workspace} task={task} revision={text(row.revision)}/>
      <EngineeringIntent key={'project-intent:' + text(row.revision)} principal={principal}
        imported={{ task, revision: text(row.revision), remoteBuildEligible }}/>
      <RunList workspace={workspace} task={task}/>
      <OutcomeEditor task={task}/>
    </>}
  </>;
}
function StartRun({ workspace, task, revision }: { workspace: string; task: string; revision: string }) {
  const base = useWorkspace();
  const [mode, setMode] = useState('Analyze');
  const [intent, setIntent] = useState('');
  const navigate = useNavigate();
  const action = useAction<Row | null>();
  function start() {
    if (intent) return;
    const run = crypto.randomUUID();
    setIntent(run);
    void action.run(async (request, signal) => {
      const current = await request(base + '/backlog/' + task, record);
      if (!sameId(current.id, task) || current.revision !== revision) throw new ApiError(409);
      const result = await request(runPath(workspace, task, run) + query({ mode }), acknowledged, { method: 'POST' });
      signal.throwIfAborted();
      navigate(link(workspace,'runs',task,run));
      return result;
    });
  }
  return <Panel title="Start an engineering run"><div className="actions"><label>Execution mode<select value={mode} onChange={event => setMode(event.target.value)} disabled={!!intent}>
    <option>Analyze</option><option>Assist</option><option>Build</option>
  </select></label>
    <Confirm label={'Start ' + mode} disabled={!!intent || action.busy} action={start}><p>Submit {mode} for the current task revision <code>{revision}</code>.</p></Confirm></div>
    <Feedback error={action.error} pending={action.busy}/>
    {intent && action.error && <p><Link to={link(workspace,'runs',task,intent)}>Check the status of the requested run</Link></p>}
  </Panel>;
}
function RunList({ workspace, task }: { workspace: string; task?: string }) {
  const base = useWorkspace();
  return <Paged path={base + (task ? '/backlog/' + task : '') + '/runs'} title={task ? 'Task runs' : 'Run history'}
    columns={keyColumns('id','mode','state','revision','enqueuedAt')} cursor={cursorBy('id')}
    action={row => uuid(row.id) && uuid(row.task ?? task) && <Link to={link(workspace,'runs',id(row.task ?? task),row.id)}>Inspect run {row.id.slice(0, 8)}</Link>}/>;
}
function RunSearch({ workspace }: { workspace: string }) {
  const base = useWorkspace();
  const features = useEngineeringFeatures();
  const disabled = features.data?.telemetry === false;
  const [dates,setDates] = useState(defaultDates);
  const [search,setSearch] = useState(false);
  const [after,setAfter] = useState<string>();
  const result = useRead(search && !disabled && !features.isPending ? base + '/observability/runs' + query({ ...dates, after }) : null, value => {
    const data = record(value);
    rows(data.runs);
    return data;
  });
  if (features.isPending) return <Panel title="Find runs by UTC window"><Feedback pending/></Panel>;
  if (disabled) return <Panel title="Find runs by UTC window"><Feedback empty="UTC run search is disabled because telemetry is off for this installation."/></Panel>;
  return <Panel title="Find runs by UTC window"><DateWindow initial={dates} onApply={window => { setAfter(undefined); setDates(window); setSearch(true); }}/>
    {search && <><Feedback error={result.error} pending={result.isPending}/>
      {!result.error && result.data && <>{rows(result.data.runs).map(row => uuid(row.task) && uuid(row.run) && <p key={row.run}>
        <Link to={link(workspace,'runs',row.task,row.run)}>{String(row.mode)} · {row.run.slice(0, 8)}</Link> <Badge value={row.state}/></p>)}
        {rows(result.data.runs).length === 0 && <Feedback empty="No authorized runs in this interval."/>}
        <button disabled={!uuid(result.data.nextAfter)} type="button" onClick={() => setAfter(text(result.data?.nextAfter))}>Next matching runs</button></>}</>}
  </Panel>;
}
function IntentCandidate({ run, revision, source }: {run: string; revision: string; source: Row}) {
  const base = useWorkspace();
  const { operation, repository, digest: sourceDigest } = source;
  const valid = uuid(operation) && uuid(repository) && digest(sourceDigest);
  const review = useRead(valid ? base + '/engineering/intents/' + operation + '/candidate' : null, value =>
    buildReview(value, {run, taskRevision: revision}, {repository: text(repository), digest: text(sourceDigest)}));
  return <Panel title="Verified local candidate">
    <Feedback error={review.error} pending={valid && review.isPending} empty={!valid ? 'Candidate scope is unavailable.' : undefined}/>
    {review.data && <><Facts data={{ digest: review.data.diffDigest, report: review.data.reportDigest, checks: review.data.checks }}/>
      {review.data.changes.map(change => <p key={change.path}><code>{change.path}</code></p>)}
      {review.data.deliveryCompleted
        ? <p role="status">The exact reviewed candidate was applied to the local source directory.</p>
        : review.data.deliveryAvailable && <p>Review delivery options in the engineering workspace or local CLI.</p>}</>}
  </Panel>;
}
function Run({ workspace, task, run }: { workspace: string; task: string; run: string }) {
  const path = runPath(workspace, task, run);
  const [tab, setTab] = useState('overview');
  const status = useRead(path, value => {
    const row = record(value);
    if (!sameId(row.id, run) || !sameId(row.task, task) || !text(row.revision)) throw new ApiError(0, 'Run identity or revision could not be verified.');
    return row;
  }, { poll: 60_000 });
  const graph = useRead(tab === 'graph' ? path + '/graph' : null, value => {
    const row = record(value);
    return { stages: rows(row.stages), lineage: object(row.lineage), lifecycle: object(row.lifecycle), attempts: rows(row.attempts ?? []) };
  });
  const mutation = useAction<Row | null>();
  const binding = status.error ? undefined : status.data;
  const direct = object(binding?.direct);
  const candidate = direct ?? object(binding?.importedCandidate);
  return <><Heading title={binding ? text(binding.mode) + ' run' : 'Run detail'} description={run}
    actions={direct ? undefined : <Link to={link(workspace,'tasks',task)}>Open source task</Link>}/>
    <Feedback error={status.error} pending={status.isPending}/>
    <Panel title="Current execution" actions={<button type="button" onClick={() => void status.refetch()}>Refresh status</button>}>
      {binding && <>
        <Facts data={binding}/>
        <div className="actions">
          <Confirm label="Continue run" disabled={mutation.busy || binding.stale === true || /^(completed|cancelled|reconciliationrequired)$/i.test(text(binding.state))} action={() => {
            void mutation.run(request => request(path + '/continue', acknowledged, { method: 'POST' }));
          }}><p>Continue this exact run under its recorded revision and current server authority.</p></Confirm>
          <Confirm label="Cancel run" disabled={mutation.busy || /^(completed|cancelled)$/i.test(text(binding.state))} action={() => {
            void mutation.run(request => request(path + '/cancel', acknowledged, { method: 'POST' }));
          }}><p>Ask the service to cancel this run. Committed effects remain in the execution record.</p></Confirm>
          <Link to={link(workspace,'clarifications')}>Open clarifications</Link>
        </div>
        <Feedback error={mutation.error} pending={mutation.busy}/>{mutation.result && <Facts data={mutation.result}/>}
      </>}
    </Panel>
    {binding && <>
      {candidate && binding.state === 'Completed' && binding.reason === 'None' &&
        <IntentCandidate run={run} revision={text(binding.revision)} source={candidate}/>}
      {direct && <RunHistory key={path} path={path+'/history'}/>}
      {!direct && <><nav aria-label="Run views" className="filters">{[['overview','Execution evidence'],['graph','Stage graph'],['output','Engineering output'],['history','Run history'],['review','Candidate & publication'],['governance','Governance evidence'],['provider-evidence','Provider evidence'],['unresolved','Unresolved dispatches'],['incidents','Personal incidents']].map(([key, title]) =>
        <button key={key} type="button" className={tab === key ? 'primary' : ''} aria-pressed={tab === key} onClick={() => setTab(key!)}>{title}</button>)}</nav>
      {tab === 'incidents' && <PersonalIncidents task={task} run={run}/>}
      {tab === 'unresolved' && <PersonalCases task={task} run={run}/>}
      {tab === 'provider-evidence' && <PersonalProviderEvidence task={task} run={run}/>}
      {tab === 'governance' && <PersonalGovernance key={[workspace,task,run].join(':')} task={task} run={run}/>}
      {tab === 'overview' && <Investigation task={task} run={run}/>}
      {tab === 'graph' && <><Feedback error={graph.error} pending={graph.isPending}/>{!graph.error && graph.data && <>
        {graph.data.lineage && <Facts data={graph.data.lineage}/>}
        {graph.data.lifecycle && <Panel title="Build progress" actions={<button type="button" onClick={() => void graph.refetch()}>Refresh stages</button>}>
          <Facts data={graph.data.lifecycle} fields={['state', 'stage', 'reasonCode', 'runDeadline', 'stageDeadline', 'approvalDeadline']
            .filter(field => graph.data?.lifecycle?.[field] != null)}/>
          {text(graph.data.lifecycle.remediation) && <p role="status">{text(graph.data.lifecycle.remediation)}</p>}
        </Panel>}
        <StageGraph stages={graph.data.stages}/>
        {graph.data.attempts.length > 0 && <Panel title="Stage attempts">{graph.data.attempts.map(attempt =>
          <Facts key={text(attempt.job)} data={attempt} fields={['stage', 'attempt', 'state', 'outcome', 'job', 'dispatch', 'leaseExpiresAt']
            .filter(field => attempt[field] != null)}/>)}</Panel>}
      </>}</>}
      {tab === 'output' && <RecordPanel path={path + '/output'} title="Engineering output"/>}
      {tab === 'history' && <RunHistory key={path} path={path+'/history'}/>}
      {tab === 'review' && <CandidateReview key={[task,run,binding.revision,binding.state].join(':')} task={task} run={run} revision={text(binding.revision)} path={path}/>}</>}
    </>}
  </>;
}
function Clarifications({ workspace }: { workspace: string }) {
  const base = useWorkspace();
  const [selected, setSelected] = useState<Row>();
  return <><Heading title="Clarifications" description="Answer outstanding questions for the exact recorded scope and task revision."/>
    <Paged path={base + '/questions'} title="Outstanding clarification" columns={keyColumns('task','run','version','scope')}
      cursor={cursorBy('run')} action={row => <button type="button" onClick={() => setSelected(row)}>Review questions</button>}/>
    {selected && <ClarificationForm key={String(selected.run) + ':' + String(selected.version)} item={selected} workspace={workspace} close={() => setSelected(undefined)}/>}
  </>;
}
function ClarificationForm({ item, workspace, close }: { item: Row; workspace: string; close: () => void }) {
  const action = useAction<Row | null>();
  const [attempted,setAttempted] = useState(false);
  const scope = object(item.scope);
  if (!uuid(item.run) || !uuid(item.task) || !version(item.version) || !scope ||
    !sameId(scope.workspace, workspace) || !sameId(scope.task, item.task) || !text(scope.revision) || !Array.isArray(item.gaps)) return <Feedback empty="Clarification scope is invalid. Refresh the run." />;
  const questions = rows(item.gaps);
  return <Panel title="Answer scoped clarification"><p>Task {item.task} · revision {text(scope.revision)} · question version {item.version}</p>
    <form className="stack" onSubmit={event => {
      event.preventDefault();
      if (attempted) return;
      const values = Object.fromEntries(new FormData(event.currentTarget));
      setAttempted(true);
      void action.run(request => request('/api/v1/runs/' + item.run + '/clarification/answer', acknowledged,
        { method: 'POST', body: { version: item.version!, scope, values: values as Row } }));
    }}>
      {questions.map((question, index) => <label key={index}>{text(question.question)}<textarea name={text(question.key)} maxLength={256} required disabled={attempted}/></label>)}
      <div className="actions"><button className="primary" disabled={attempted || !questions.length}>Submit scoped answers</button>
        <button type="button" onClick={close}>Close</button><Link to={link(workspace,'runs',item.task,item.run)}>Open run</Link></div>
    </form><Feedback error={action.error} pending={action.busy}/>{action.result !== undefined && !action.error && <p role="status">Clarification response recorded. Refresh the run before continuing.</p>}
  </Panel>;
}
function PersonalUsage() {
  const features = useEngineeringFeatures();
  return <><Heading title="Usage and credits" description="Personal allowance, reservations, settlement and resource consumption."/>
    <Finance personal telemetry={features.isPending ? null : features.data?.telemetry}/><Usage personal/></>;
}
export default function Engineer({ route, principal }: { route: Route; principal: string }) {
  const { workspace, page, args } = route;
  const [task, run] = args;
  if (page === 'overview') return <Overview workspace={workspace}/>;
  if (page === 'projects') return <Projects key={workspace} workspace={workspace} principal={principal}/>;
  if (page === 'tasks') return uuid(task) ? <Task key={task} workspace={workspace} task={task} principal={principal}/> : <><Heading title="My work" description="Assigned and delegated tasks visible to your current membership."/>
    <TaskList workspace={workspace}/></>;
  if (page === 'runs') return uuid(task) && uuid(run) ? <Run key={task + run} workspace={workspace} task={task} run={run}/> :
    <><Heading title="Runs" description="Inspect execution status and retained workflow evidence."/><RunList workspace={workspace}/><RunSearch workspace={workspace}/></>;
  if (page === 'clarifications') return <Clarifications workspace={workspace}/>;
  if (page === 'usage') return <PersonalUsage/>;
  if (page === 'quality') return <><Heading title="Quality and outcomes" description="Reviewed outcomes, coverage and weekly personal activity."/><WeeklyReports workspace={workspace} principal={principal}/></>;
  if (page === 'recovery') return <><Heading title="Personal recovery" description="Open a run to inspect its exact candidate and recovery evidence."/><RunList workspace={workspace}/></>;
  return <Heading title="Page unavailable"/>;
}
export function TaskList({ workspace, admin = false }: { workspace: string; admin?: boolean }) {
  const base = useWorkspace();
  const features = useEngineeringFeatures();
  if (features.isPending) return <Panel title="Assigned tasks"><Feedback pending/></Panel>;
  if (features.data?.workSources === false)
    return <Panel title="Assigned tasks"><Feedback empty="Work-source integration is disabled for this installation."/></Panel>;
  return <Paged path={base + '/backlog'} title={admin ? 'Workspace backlog' : 'Assigned tasks'} columns={taskColumns} cursor={cursorBy('id')}
    filter={row => [taskKey(row), taskName(row), row.revision, object(row.issue)?.status].join(' ')}
    action={row => uuid(row.id) && <Link to={admin ? href('admin',workspace,'backlog',row.id) : link(workspace,'tasks',row.id)}>Open {taskKey(row)}</Link>}/>;
}
