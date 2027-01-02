import {useContext} from 'react';
import {BillingAuthority,terminalReceipt,settleTerminalReceipt} from './billing-reconciliation';
import { useState } from 'react';
import { id, object, query, record, rows, text, uuid, version, type Row } from '../api';
import { useAction, useRead, useWorkspace, useScope } from '../session';
import { Badge, Confirm, Facts, Feedback, Panel, Table, Pager } from '../ui';
import { Icon } from '../icons';
import { acknowledged, cursorBy, keyColumns, Paged, RecordPanel, safeRows } from './data';

export function Incidents() {
  const base = useWorkspace() + '/observability';
  const incidents = useRead(base + '/incidents', rows, { poll: 120_000 });
  const policies = useRead(base + '/policies', rows);
  const [rule, setRule] = useState('');
  const [state,setState] = useState('');
  const notifications = useRead(base + '/notifications', rows);
  const incident = incidents.error ? undefined : incidents.data?.find(row => row.rule === rule);
  const available = incidents.error ? [] : incidents.data ?? [];
  const policy = policies.error ? undefined : policies.data?.find(row => row.rule === rule);
  return <><Panel title="Workspace incident queue" actions={<button type="button" onClick={() => void incidents.refetch()}>Refresh incidents</button>}>
    <label>Incident state<select value={state} onChange={event => setState(event.target.value)}><option value="">All states</option>
      {[...new Set(available.map(row => text(row.state)))].filter(Boolean).map(name => <option key={name}>{name}</option>)}</select></label>
    <Feedback error={incidents.error} pending={incidents.isPending}/>
    {!incidents.error && incidents.data && <Table caption="Workspace incidents" data={available.filter(row => !state || row.state === state)}
      columns={[...keyColumns('rule','revision','policyVersion'), { key: 'state', render: row => <Badge value={row.state}/> }, ...keyColumns('evaluatedAt','severity')]}
      actions={row => uuid(row.rule) && <button type="button" onClick={() => setRule(String(row.rule))}>Inspect incident {String(row.rule).slice(0,8)}</button>}/>
    }</Panel>
    {incident && <IncidentDetail key={[incident.rule,incident.revision].join(':')} base={base} row={incident} policy={policy}/>}
    <Panel title="Notification delivery history"><Feedback error={notifications.error} pending={notifications.isPending}/>
      {!notifications.error && notifications.data && <Table caption="Notification delivery" data={notifications.data}/>}</Panel></>;
}
function IncidentDetail({ base, row, policy }: { base: string; row: Row; policy?: Row }) {
  const path = base + '/incidents/' + id(row.rule);
  const [attempted,setAttempted] = useState(false);
  const history = useRead(path + '/history', rows);
  const rule = useRead(base + '/policies/' + id(row.rule) + '/versions' +
    query({ after: version(row.policyVersion) ? Math.max(0, row.policyVersion - 1) : undefined }), rows);
  const historical = rule.error ? undefined : rule.data?.map(entry => object(entry.policy)).find(entry => entry?.version === row.policyVersion);
  const exact = historical ?? (policy?.version === row.policyVersion ? policy : undefined);
  const ack = useAction<Row | null>();
  return <Panel title="Incident evidence and acknowledgement"><Facts data={row}/>
    <details open><summary>Exact policy and baseline version</summary>{exact ? <Facts data={exact}/> : <Feedback error={rule.error} pending={rule.isPending} empty="Exact policy version is unavailable in the retained page."/>}</details>
    <Confirm label="Acknowledge incident" disabled={attempted || !version(row.revision) || !['Open','Escalated'].includes(text(row.state))} action={() => {
      setAttempted(true);
      void ack.run(request => request(path + '/ack' + query({ revision: Number(row.revision) }), acknowledged, { method: 'POST' }));
    }}><p>Acknowledge observed incident revision {String(row.revision)} and policy version {String(row.policyVersion)}.</p></Confirm>
    <Feedback error={ack.error} pending={ack.busy}/>
    <details open><summary>Recorded incident transitions</summary><Feedback error={history.error} pending={history.isPending}/>
      {!history.error && history.data && <Table caption="Incident transitions" data={history.data}/>}</details>
  </Panel>;
}
const metrics = ['QueueAgeSeconds','ReconciliationBacklog','HeldUsd','SettledUsd','SettlementDiscrepancies','FailureRate','VerificationPassRate','FirstPassRate','ClarificationRate','Timeouts'];
export function Policies() {
  const base = useWorkspace() + '/observability/policies';
  const result = useRead(base, rows);
  const [selected, setSelected] = useState<Row>();
  const [after,setAfter] = useState<number>();
  const versions = useRead(selected && uuid(selected.rule) ? base + '/' + selected.rule + '/versions' + query({ after }) : null, rows);
  const data = safeRows(result.error ? null : result.data);
  return <><Panel title="Operational policy versions"><Feedback error={result.error} pending={result.isPending}/>
    {!result.error && result.data && <Table caption="Current operational policies" data={data}
      columns={keyColumns('rule','version','metric','enabled','severity','minimumSamples','threshold')}
      actions={row => <button type="button" onClick={() => { setSelected(row); setAfter(undefined); }}>Inspect rule {text(row.rule).slice(0,8)}</button>}/>}</Panel>
    {selected && <Panel title="Selected rule and baselines"><Facts data={selected}/><Feedback error={versions.error} pending={versions.isPending}/>
      {!versions.error && versions.data && <><Table caption="Retained policy versions" data={versions.data}/>
        <Pager next={{ label: 'Next policy versions', disabled: !version(object(versions.data.at(-1)?.policy)?.version), go: () => {
          const current = object(versions.data?.at(-1)?.policy)?.version; if (version(current)) setAfter(current);
        } }}/></>}</Panel>}
    <PolicyForm key={String(selected?.rule) + ':' + String(selected?.version)} current={selected} path={base}/>
    <Panel title="Governance and audit availability"><p>Current incident rules and their baselines are available here. Workspace-wide governance journal retrieval and policy delegation require server APIs for those scopes.</p></Panel>
  </>;
}
function PolicyForm({ path,current }: { path: string; current?: Row }) {
  const result = useAction<Row|null>();
  const [attempted,setAttempted] = useState(false);
  const [draft,setDraft] = useState<Row | null>(null);
  const rule = current?.rule;
  const revision = typeof current?.version === 'number' ? current.version + 1 : 1;
  const metric = text(current?.metric) || metrics[0];
  const unavailable = !!current && (!metrics.includes(metric ?? '') || !!current.baseline);
  return <Panel title={current ? 'Propose next rule version' : 'Create workspace incident rule'}>
    {unavailable ? <p>Use the operator policy workflow to validate the exact baseline or instance measurement scope for this rule.</p> :
      <form className="stack narrow" onChange={() => setDraft(null)} onSubmit={event => {
        event.preventDefault();
        const fields = new FormData(event.currentTarget);
        const number = (key: string) => Number(fields.get(key));
        setDraft({ rule: uuid(rule) ? rule : crypto.randomUUID(), version: revision, metric: String(fields.get('metric')),
          enabled: fields.has('enabled'), windowSeconds: number('window'), minimumSamples: number('samples'), threshold: number('threshold'),
          atOrAbove: fields.has('above'), severity: number('severity'), escalateSeconds: number('escalate'), baseline: null });
      }}>
        <label>Metric<select name="metric" defaultValue={metric}>{metrics.map(name => <option key={name}>{name}</option>)}</select></label>
        <label>Window (seconds)<input name="window" type="number" min="1" max="8035200" defaultValue={Number(current?.windowSeconds ?? 3600)} required/></label>
        <label>Minimum samples<input name="samples" type="number" min="1" max="4096" defaultValue={Number(current?.minimumSamples ?? 1)} required/></label>
        <label>Threshold in metric units<input name="threshold" type="number" min="0" step="any" defaultValue={Number(current?.threshold ?? 1)} required/></label>
        <label>Severity<input name="severity" type="number" min="1" max="4" defaultValue={Number(current?.severity ?? 2)} required/></label>
        <label>Escalation (seconds)<input name="escalate" type="number" min="1" max="2592000" defaultValue={Number(current?.escalateSeconds ?? 900)} required/></label>
        <label className="checkbox"><input name="enabled" type="checkbox" defaultChecked={!current || current.enabled === true}/> Enabled</label>
        <label className="checkbox"><input name="above" type="checkbox" defaultChecked={!current || current.atOrAbove === true}/> Alert at or above threshold</label>
        <button disabled={attempted || revision > 1024}>Review rule version</button>
        {draft && <Confirm label="Record policy version" disabled={attempted} action={() => {
          setAttempted(true);
          void result.run(request => request(path + '/' + id(draft.rule), acknowledged, { method: 'POST', body: draft }));
        }}><Facts data={draft}/></Confirm>}
      </form>}
    <Feedback error={result.error} pending={result.busy}/>{result.result !== undefined && <p role="status">Policy version recorded.</p>}
  </Panel>;
}
export function Recovery() {
  const billing=useContext(BillingAuthority);
  const workspace=useScope().workspace;
  const [billingGeneration,setBillingGeneration]=useState<number>();
  const base = useWorkspace() + '/reconciliation';
  const [selection,setSelection] = useState<Row>();
  const result = useAction<Row>();
  const intent=selection?terminalReceipt(workspace,selection):null;
  const showResult=billingGeneration===undefined || billing?.generation===billingGeneration;
  return <><Paged path={base} title="Unresolved execution effects" columns={keyColumns('job','dispatch','version','reason')} cursor={cursorBy('job')}
    action={row => <button type="button" onClick={() => { result.clear(); setBillingGeneration(undefined); setSelection(row); }}>Inspect receipt</button>}/>
    <Panel title="Recorded receipt recovery"><p>Apply an existing receipt to resolve a known effect. Check the latest execution record if the outcome remains uncertain.</p>
      {selection && <><Facts data={selection}/>
        <Confirm label="Apply recorded receipt" disabled={result.busy || !uuid(selection.job) || !uuid(selection.dispatch) || !version(selection.version)} action={() => {
          setSelection(undefined);
          void result.run(request => request(base + '/' + id(selection.job) + '/receipts/' + id(selection.dispatch) + query({ version: Number(selection.version) }), record, { method:'POST' }));
        }}><p>Resolve dispatch {String(selection.dispatch)} at recorded version {String(selection.version)}.</p></Confirm>
        {billing && intent && <Confirm label="Reconcile recorded billing receipt" disabled={result.busy} action={()=>{
          setSelection(undefined);setBillingGeneration(billing.generation);
          void result.run((_request,signal)=>settleTerminalReceipt(billing,intent,signal));
        }}><p>Apply the terminal receipt for this dispatch and workspace at version {intent.expectedVersion}. Unknown usage remains held.</p></Confirm>}</>}
      {showResult && <><Feedback error={result.error} pending={result.busy}/>{result.result && <><Facts data={result.result}/>
        {billingGeneration!==undefined && result.result.state==='ReconciliationRequired' && <p role="status">This dispatch still requires reconciliation. Its uncertain exposure remains held.</p>}</>}</>}</Panel></>;
}
export function Sources() {
  const base = useWorkspace() + '/work-sources';
  const [selected,setSelected] = useState<Row>();
  return <><Paged path={base} title="Connected work sources" columns={keyColumns('container','availability','enabled','version','mappingVersion','freshUntil')}
    cursor={row => ({ afterConnection: text(row.connection), afterContainer: text(row.container) })}
    action={row => <button type="button" onClick={() => setSelected(row)}>Manage {text(row.container)}</button>}/>
    {selected && uuid(selected.connection) && <SourceDetails key={[selected.connection,selected.container,selected.mappingVersion].join(':')} row={selected}/>}</>;
}
function SourceDetails({ row }: { row: Row }) {
  const base = useWorkspace();
  const connection = base + '/work-sources/' + id(row.connection);
  const container = text(row.container);
  const [account,setAccount] = useState('');
  const [principal,setPrincipal] = useState('');
  const [changes,setChanges] = useState(false);
  const action = useAction<Row | null>();
  const mappingVersion = useRead(base + '/work-sources' + query({ limit: 50 }), rows);
  const current = (mappingVersion.error ? undefined : mappingVersion.data)?.find(item => item.connection === row.connection && item.container === container) ?? row;
  const members = useRead(base + '/members?limit=50', rows);
  const history = useRead(changes ? connection + '/history' + query({ container }) : null, rows);
  return <><RecordPanel title="Source synchronization checkpoint" path={connection + query({ container })}/>
    <Panel title="Source synchronization"><p>Synchronization uses the currently registered connector and its existing authority.</p>
      <div className="actions">
        {[false,true].map(reconcile => <Confirm key={String(reconcile)} label={reconcile ? 'Reconcile source scan' : 'Synchronize source'} disabled={action.busy} action={() => {
          void action.run(request => request(connection + '/sync' + query({ container, reconcile }), acknowledged, { method: 'POST' }));
        }}><p>{reconcile ? 'Reconcile the source scan' : 'Request a source synchronization'} for {container}.</p></Confirm>)}
        <button type="button" onClick={() => setChanges(!changes)}>{changes ? 'Hide' : 'View'} source history</button>
      </div><Feedback error={action.error} pending={action.busy}/>{action.result && <Facts data={action.result}/>}
      {changes && <><Feedback error={history.error} pending={history.isPending}/>{!history.error && history.data && <Table caption="Source history" data={history.data}/>}</>}
    </Panel>
    <Paged path={connection + '/mappings'} extra={{ container }} title="Verified account mappings" columns={keyColumns('account','principal')}
      cursor={item => ({ afterAccount: text(item.account) })} action={item => <button type="button" className="icon" title="Edit mapping" aria-label="Edit mapping" onClick={() => { setAccount(text(item.account)); setPrincipal(text(item.principal)); }}><Icon name="pencil"/></button>}/>
    <Panel title="Update source-account mapping"><div className="filters">
      <label>Source account<input value={account} maxLength={512} onChange={event => setAccount(event.target.value)}/></label>
      <label>Verified workspace principal<select value={principal} onChange={event => setPrincipal(event.target.value)}><option value="">Clear mapping</option>
        {safeRows(members.error ? null : members.data).map(member => uuid(member.principal) && <option key={member.principal}>{member.principal}</option>)}</select></label>
      <Confirm label="Save versioned mapping" disabled={action.busy || !account.trim() || !version(current.mappingVersion)} action={() => {
        void action.run(request => request(connection + '/mapping' + query({ container, account, verifiedPrincipal: principal || undefined, version: Number(current.mappingVersion) }),
          acknowledged, { method: 'PUT' }));
      }}><p>Apply mapping version {String(current.mappingVersion)} for account {account} in {container}.</p></Confirm>
    </div>{action.result === null && <p role="status">The source operation was acknowledged by the Worker.</p>}</Panel>
  </>;
}
