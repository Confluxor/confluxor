import { useState } from 'react';
import { object, query, record, text } from '../api';
import { useRead, useWorkspace } from '../session';
import { display, Facts, Feedback, MetricCards, Panel, Table } from '../ui';
import { DateWindow, defaultDates, DetailsSections, keyColumns, Provenance, safeRows, useOperational, ViewSeries } from './data';

const dimensions = ['provider','model','model-revision','role','funding','repository','repository-base','admission-day-utc'];
export function monetary(value: string) {
  if (!/^\d{1,13}(\.\d{1,6})?$/.test(value)) return null;
  const normalize = (amount: string) => amount.replace(/^0+(?=\d)/,'').replace(/(\.\d*?)0+$/,'$1').replace(/\.$/,'');
  const number = Number(value);
  return normalize(String(number)) === normalize(value) ? number : null;
}
export function Finance({ personal = false, telemetry = true }: { personal?: boolean; telemetry?: boolean | null }) {
  const view = personal ? 'self-financial' : 'financial';
  const [dates, setDates] = useState(defaultDates);
  const [pendingDimension,setPendingDimension] = useState('');
  const [dimension,setDimension] = useState('');
  const base = useWorkspace();
  const balance = useRead(personal ? base + '/balance' : null, record, { refetchOnMount: 'always' });
  const balancePending = !balance.isFetchedAfterMount || balance.isFetching;
  const result = useOperational(view, dates, { dimension: dimension || undefined }, telemetry === true);
  const envelope = result.error ? undefined : result.data;
  const finance = object(envelope?.data);
  const trends = safeRows(finance?.trends);
  return <>
    {personal && <Panel title="Current credit balance"><Feedback error={balance.error} pending={balancePending}/>
      {!balance.error && !balancePending && balance.data && <Facts data={{ version: balance.data.version ?? null, ...(object(balance.data.balance) ?? { balance: null }) }}/>}</Panel>}
    {telemetry !== true ? <Panel title="Financial reporting window">
      <Feedback pending={telemetry === null} empty={telemetry === false ? "Operational telemetry is disabled for this installation." : undefined}/>
    </Panel> : <Panel title="Financial reporting window"><DateWindow onApply={window => { setDates(window); setDimension(pendingDimension); }}>
      <label>Attribution dimension<select value={pendingDimension} onChange={event => setPendingDimension(event.target.value)}><option value="">All permitted dimensions</option>
        {dimensions.map(key => <option key={key}>{key}</option>)}</select></label></DateWindow>
      <Feedback error={result.error} pending={result.isPending}/>{envelope && <Provenance data={envelope}/>}
    </Panel>}
    {finance && <>
      <MetricCards entries={[
        { name: 'Known settlement', value: finance.knownSettledUsd, unit: 'USD' }, { name: 'Reserved', value: finance.reservedUsd, unit: 'USD' },
        { name: 'Held', value: finance.heldUsd, unit: 'USD' }, { name: 'Unknown exposure', value: finance.unknownExposureUsd, unit: 'USD' },
        { name: 'Unresolved settlement', value: finance.reconciliationBacklog, unit: 'records' },
      ]}/>
      <div className="grid"><ViewSeries title="Known settled charges" unit="USD per UTC admission day" data={trends} dateKey="admissionDayUtc" valueKey="knownSettledUsd"/>
        <ViewSeries title="Observed input tokens" unit="tokens per UTC admission day" data={trends} dateKey="admissionDayUtc" valueKey="inputTokens"/>
        <ViewSeries title="Observed output tokens" unit="tokens per UTC admission day" data={trends} dateKey="admissionDayUtc" valueKey="outputTokens"/>
        <ViewSeries title="Charges with unknown outcome" unit="charges per UTC admission day" data={trends} dateKey="admissionDayUtc" valueKey="unknownCharges"/></div>
      <Panel title="Allowance limits and funding consumption">
        <Table caption="Allowance limits by funding resource and currency" data={safeRows(finance.limits)}/>
        <h3>Consumption in each funding mode</h3><Table caption="Consumption by funding mode and unit" data={safeRows(finance.consumption)}/>
        <DetailsSections data={finance} keys={['trends','efficiency','spendingEstimate']}/>
      </Panel>
      <Panel title="Cost attribution">
        <Table caption="Cost by specified attribution dimension" data={safeRows(finance.attribution)} columns={keyColumns('dimension','value','effects','knownUsd','unknown','reservedUsd','heldUsd')}/>
        <DetailsSections data={finance} keys={['discrepancies','releasedUsd','failedRunUsd','revisionUsd','reviewUsd','retryUsd',
          'unattributableRetriedJobs','measuredReconciliations','reconciliationP50Ms','reconciliationP95Ms']}/>
      </Panel>
    </>}
  </>;
}
export function Usage({ personal, member }: { personal?: boolean; member?: string }) {
  const base = useWorkspace();
  const [range,setRange] = useState(defaultDates);
  const path = base + (member ? '/members/' + member + '/activity' : personal ? '/activity/self' : '/activity');
  const result = useRead(path + query({ fromUtc: range.from + 'T00:00:00Z', toUtc: range.until + 'T00:00:00Z' }), record);
  const data = result.error ? undefined : result.data;
  const modes = safeRows(data?.modes);
  const modeName = (value: unknown) => ({ '0': 'Analyze', '1': 'Build', '2': 'Assist' })[String(value)] ?? text(value);
  return <Panel title={member ? 'Member usage' : personal ? 'Personal activity' : 'Workspace activity'}>
    <DateWindow initial={range} onApply={setRange}/><Feedback error={result.error} pending={result.isPending}/>
    {data && <><Facts data={Object.fromEntries(Object.entries(data).filter(([, value]) => value === null || typeof value !== 'object'))}/>
      <MetricCards entries={modes.map(row => ({ name: modeName(row.mode), value: row.distinctCompleted, unit: 'completed tasks' }))}/>
      <DetailsSections data={data} keys={Object.keys(data).filter(key => data[key] && typeof data[key] === 'object')}/></>}
    {data && <p className="meta">Authoritative activity projection · {display(data.fromUtc)} to {display(data.toUtc)}</p>}
  </Panel>;
}
