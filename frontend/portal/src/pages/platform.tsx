import { useState } from 'react';
import { ApiError, object, record, rows, uuid, type Row } from '../api';
import { useAction, useRead } from '../session';
import { Link } from '../app';
import { href, type Route } from '../routes';
import { Badge, Facts, Feedback, Heading, Identifier, MetricCards, Panel, Table } from '../ui';
import { DetailsSections, keyColumns, safeRows, ViewSeries } from './data';
import { configuration } from '../proposed';

const endpoints = '/api/v1/observability/operations';
function operations(value: unknown) {
  const envelope = record(value);
  if (envelope.version !== 1 || !Array.isArray(envelope.history) || !Array.isArray(envelope.timings))
    throw new ApiError(0, 'Invalid instance telemetry response.');
  rows(envelope.history);
  rows(envelope.timings);
  if (envelope.latest !== null) record(envelope.latest);
  return envelope;
}
function useOperations(interval = 60_000) { return useRead(endpoints, operations, { poll: interval }); }
function PlatformOverview() {
  const ready = useRead('/health/ready', () => true, { public: true, poll: 60_000 });
  const result = useOperations();
  const data = result.error ? undefined : result.data;
  const latest = object(data?.latest);
  const scheduler = object(latest?.scheduler);
  return <><Heading title="Platform overview" description="Instance readiness, operating conditions and the current workload." />
    <MetricCards entries={[
      { name: 'Service readiness', value: ready.isPending ? 'Checking' : ready.error ? 'Unavailable' : 'Ready' },
      { name: 'Queued and deferred', value: scheduler?.queued, unit: 'jobs' }, { name: 'Running', value: scheduler?.running, unit: 'jobs' },
      { name: 'Open operations alerts', value: data?.activeAlerts, unit: 'incidents' },
    ]}/>
    <Feedback error={result.error} pending={result.isPending} />
    <div className="grid">
      <Panel title="Infrastructure status" actions={<Link to={href('platform', '', 'operations')}>Open infrastructure</Link>}>
        <Facts data={{ sampleFreshness: data?.freshness ?? null, observedAt: latest?.observedAt ?? null,
          databaseHealth: latest?.databaseHealth ?? null, schemaReadiness: latest?.schemaReadiness ?? null,
          source: data?.source ?? null }}/>
      </Panel>
      <Panel title="Workload and recovery" actions={<Link to={href('platform', '', 'incidents')}>Open recovery</Link>}>
        <Facts data={{ paused: scheduler?.paused ?? null, activeLeases: scheduler?.activeLeases ?? null,
          unresolvedExecutions: scheduler?.reconciliation ?? null, retryClaims: scheduler?.retryClaims ?? null }}/>
      </Panel>
    </div>
    <div className="link-grid">{[['providers','Provider qualification'],['finance','Global funding availability'],['governance','Governance and transport'],['configuration','Configuration inventory']].map(([page, label]) =>
      <Link key={page} className="tile-link" to={href('platform', '', page)}>{label}</Link>)}</div>
  </>;
}
function Infrastructure() {
  const [interval, setInterval] = useState(60_000);
  const result = useOperations(interval);
  const data = result.error ? undefined : result.data;
  const latest = object(data?.latest);
  const history = safeRows(data?.history);
  return <><Heading title="Infrastructure" description="Retained Worker, database, scheduler and host measurements."
    actions={<div className="actions"><label>Refresh interval<select value={interval} onChange={event => setInterval(Number(event.target.value))}>
      <option value={60000}>1 minute</option><option value={120000}>2 minutes</option><option value={300000}>5 minutes</option>
    </select></label><button type="button" onClick={() => void result.refetch()}>Refresh now</button></div>} />
    <Feedback error={result.error} pending={result.isPending} />
    {data && <><p className="meta" role="status">{String(data.source)} · Sample freshness <Badge value={data.freshness}/> · {history.length} retained samples</p>
      {!latest ? <Feedback empty="Waiting for the first retained sample." /> : <><MetricCards entries={[
        { name: 'Process CPU', value: latest.processCpuCores, unit: 'effective cores' }, { name: 'Resident memory', value: latest.residentBytes, unit: 'bytes' },
        { name: 'Database read', value: latest.databaseReadMilliseconds, unit: 'milliseconds' }, { name: 'Export failures', value: latest.exportFailures, unit: 'cumulative count' },
      ]}/>
      <div className="grid">{[
        ['CPU utilization','effective cores','processCpuCores'],['Resident memory','bytes','residentBytes'],
        ['Host network receive','bytes per second','hostNetworkReceiveBytesPerSecond'],['Host network send','bytes per second','hostNetworkSendBytesPerSecond'],
        ['Database read latency','milliseconds','databaseReadMilliseconds'],['Storage occupied','bytes','volumeUsedBytes'],
      ].map(([title, unit, field]) => <ViewSeries key={field} title={title!} unit={unit!} data={history} dateKey="observedAt" valueKey={field!}/>)}</div>
      <Panel title="Scheduler and database"><Facts data={object(latest.scheduler) ?? { state: null }}/><DetailsSections data={latest} keys={['databasePool']}/></Panel>
      <Panel title="Latest retained measurement"><Facts data={latest} fields={Object.keys(latest).filter(key => !['providers','scheduler','databasePool'].includes(key))}/></Panel></>}
      <Panel title="Retained operation latency"><Table caption="Operation latency in milliseconds" data={safeRows(data.timings)} columns={keyColumns('operation','samples','minMs','p50Ms','p95Ms','p99Ms','maxMs','smallSample','coverage')}/></Panel></>}
  </>;
}
function Queue() {
  const [task, setTask] = useState('');
  const [telemetry, setTelemetry] = useState('');
  const action = useAction<Row>(false);
  const spans = useRead(telemetry && uuid(telemetry) ? '/api/v1/tasks/' + telemetry + '/telemetry' : null, record);
  function send(method: 'GET' | 'PUT') {
    const current = task || (method === 'PUT' ? crypto.randomUUID() : '');
    if (!uuid(current)) return;
    setTask(current);
    setTelemetry('');
    void action.run(request => request('/api/v1/tasks/' + current, record, { method }));
  }
  return <Panel title="Queue diagnostics"><p>Submit a synthetic local queue check or inspect a known receipt. If a submission outcome is unavailable, keep the ID and check its status.</p>
    <div className="filters"><label>Diagnostic ID<input value={task} onChange={event => { setTask(event.target.value); setTelemetry(''); action.clear(); }} maxLength={36}/></label>
      <button type="button" className="primary" disabled={action.busy || !!task && !uuid(task)} onClick={() => send('PUT')}>Submit queue check</button>
      <button type="button" disabled={action.busy || !uuid(task)} onClick={() => send('GET')}>Check status</button>
      <button type="button" disabled={!uuid(task)} onClick={() => setTelemetry(task)}>View task telemetry</button></div>
    <Feedback error={action.error} pending={action.busy}/>
    {action.result && <Facts data={action.result}/>}
    {telemetry && <Feedback error={spans.error} pending={spans.isPending}/>}
    {telemetry && !spans.error && spans.data && <Facts data={spans.data}/>}
  </Panel>;
}
function PlatformProviders() {
  const result = useOperations();
  const latest = object(result.error ? undefined : result.data?.latest);
  return <><Heading title="Providers and models" description="Qualification evidence comes from the Worker’s registered provider observations." />
    <Panel title="Qualification observations"><Feedback error={result.error} pending={result.isPending}/>
      {!result.error && result.data && <><p className="meta">Source {String(result.data.source)} · {String(latest?.observedAt ?? 'Sample unavailable')} · {String(result.data.freshness)}</p>
        <Table caption="Provider qualification observations" data={safeRows(latest?.providers)}/></>}</Panel>
    <ConfigurationSection names={['providers','models','credentials','routing']}/></>;
}
function Trust() {
  const result = useOperations();
  const latest = object(result.error ? undefined : result.data?.latest);
  const crypto = useRead('/health/identity-crypto', record, { public: true });
  return <><Heading title="Governance and trust" description="Instance transport policy, measured access denials and configuration availability." />
    <div className="grid"><Panel title="Transport policy"><Feedback pending={crypto.isPending} error={crypto.error}/>{!crypto.error && crypto.data && <Facts data={crypto.data}/>}</Panel>
      <Panel title="Observed access denials"><Feedback pending={result.isPending} error={result.error}/>
        {latest && <Facts data={{ observedAt: latest.observedAt ?? null, authenticationDenials: latest.authenticationDenials ?? null, authorizationDenials: latest.authorizationDenials ?? null }}/>}</Panel></div>
    <ConfigurationSection names={['governance','credentials']}/></>;
}
function PlatformIncidents() {
  const result = useOperations();
  const data = result.error ? undefined : result.data;
  return <><Heading title="Incidents and recovery" description="Instance alert totals, unresolved scheduler work and local diagnostics." />
    <Panel title="Instance alert and recovery signals"><Feedback error={result.error} pending={result.isPending}/>
      {data && <MetricCards entries={[{ name: 'Active operations alerts', value: data.activeAlerts, unit: 'incidents' },
        { name: 'Unresolved executions', value: object(object(data.latest)?.scheduler)?.reconciliation, unit: 'jobs' }]}/>}
      <p className="meta">Incident records and receipt recovery require separately verified workspace access.</p></Panel>
    <Queue/><ConfigurationSection names={['recovery']}/></>;
}
function ConfigurationSection({ names }: { names: string[] }) {
  const [filter, setFilter] = useState('');
  const entries = configuration.filter(row => names.includes(row.module));
  const found = entries.filter(row => !filter || Object.values(row).some(value => value.toLowerCase().includes(filter.toLowerCase())));
  return <Panel title="Configuration availability">
    {entries.length > 1 && <div className="filters"><label>Search configuration capabilities<input type="search" value={filter}
      onChange={event => setFilter(event.target.value)}/></label></div>}
    <Table caption="Platform configuration availability" data={found}
      columns={keyColumns('capability','availability','authority','activation')}/></Panel>;
}
export default function Platform({ route }: { route: Route }) {
  if (route.page === 'overview') return <PlatformOverview/>;
  if (route.page === 'operations') return <Infrastructure/>;
  if (route.page === 'providers') return <PlatformProviders/>;
  if (route.page === 'governance') return <Trust/>;
  if (route.page === 'incidents') return <PlatformIncidents/>;
  if (route.page === 'finance') return <><Heading title="Global funding and usage" description="Backend availability for platform-wide funding and financial reconciliation."/><ConfigurationSection names={['funding']}/></>;
  if (route.page === 'configuration') return <><Heading title="Platform configuration" description="Available administration paths for this deployment."/>
    <ConfigurationSection names={configuration.map(row => row.module)}/>
    <Panel title="Optional telemetry export"><p>Native dashboards use Worker and PostgreSQL evidence. Polling here uses the management API. Prometheus scraping and destination-bound OTLP export require separate deployment configuration and authority.</p>
      <p>Use the Prometheus-compatible metrics endpoint with a scoped collector. Grafana and OpenObserve can consume data through an authorized collector or receiver.</p>
      <Identifier value="/api/v1/observability/metrics"/></Panel></>;
  return <Heading title="Page unavailable" />;
}
