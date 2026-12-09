import { useRef, useState } from 'react';
import { ApiError, digest, record, sameId, uuid, version } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback } from '../ui';
import { providersInput, type deploymentSettings } from './configuration-plan';

const route = '/api/v1/platform/configuration/';
export const lifecycleActions = ['stage','activate','rollback'] as const;
type Action = typeof lifecycleActions[number];
const fail = () => new ApiError(0,'The configuration lifecycle response could not be verified.');
const hash = (v:unknown): v is string => digest(v) && v === v.toLowerCase();
const switches = ['admissionEnabled','dispatchEnabled','publicationEnabled'] as const;
type Values = Pick<ReturnType<typeof deploymentSettings>,typeof switches[number] | 'disabledProviders'>;
type Intent = {version:1; operation:string; expectedBase:string; expectedVersion:number; sourceVersion:number; proposed:Values|null};

export function lifecycleEvent(input:unknown) {
  const e = record(input), v = record(e.value);
  if (!version(e.version) || e.version === 0 || !uuid(e.operation) || !uuid(e.actor) || !hash(e.baseRevision) ||
      !version(e.sourceVersion) || e.sourceVersion >= e.version ||
      !(e.action === 'stage' && e.sourceVersion === 0 || e.action === 'activate' && e.sourceVersion > 0 || e.action === 'rollback') ||
      !hash(v.revision) || typeof v.admissionEnabled !== 'boolean' || typeof v.dispatchEnabled !== 'boolean' || typeof v.publicationEnabled !== 'boolean' ||
      !Array.isArray(v.disabledProviders) || !v.disabledProviders.every((id):id is string => typeof id === 'string' && /^[A-Za-z0-9._-]{1,128}$/.test(id)) ||
      providersInput(v.disabledProviders.join(',')) === null) throw fail();
  return {version:e.version,operation:e.operation,actor:e.actor,action:e.action,sourceVersion:e.sourceVersion,baseRevision:e.baseRevision,
    value:{revision:v.revision,admissionEnabled:v.admissionEnabled,dispatchEnabled:v.dispatchEnabled,publicationEnabled:v.publicationEnabled,disabledProviders:v.disabledProviders}};
}
export function lifecycleState(input:unknown) {
  const s = record(input);
  const selected = s.selected === null ? null : lifecycleEvent(s.selected);
  const latest = s.latest === null ? null : lifecycleEvent(s.latest);
  if (!(s.owner === 'managed' || s.owner === 'deployment') || !version(s.version) || !version(s.loadedVersion) ||
      !hash(s.baseRevision) || !hash(s.runningRevision) || s.loadedVersion > (selected?.version ?? 0) ||
      s.version !== (latest?.version ?? 0) || selected && (selected.version > s.version || selected.action === 'stage') ||
      !Array.isArray(s.rollbackVersions) || !s.rollbackVersions.every((v):v is number => version(v) && !!selected && v < selected.version) ||
      new Set(s.rollbackVersions).size !== s.rollbackVersions.length ||
      s.owner === 'deployment' && (s.version !== 0 || s.baseRevision !== s.runningRevision)) throw fail();
  return {owner:s.owner,version:s.version,baseRevision:s.baseRevision,runningRevision:s.runningRevision,loadedVersion:s.loadedVersion,
    selected,latest,rollbackVersions:s.rollbackVersions};
}
type State = ReturnType<typeof lifecycleState>;
export function lifecycleReceipt(raw:unknown, action:Action, intent:Intent, actor:string) {
  const e = lifecycleEvent(raw);
  const proposed = intent.proposed;
  if (e.version !== intent.expectedVersion + 1 || !sameId(e.operation,intent.operation) || !sameId(e.actor,actor) ||
      e.action !== action || e.sourceVersion !== intent.sourceVersion || e.baseRevision !== intent.expectedBase ||
      proposed && (switches.some(field => proposed[field] !== e.value[field]) ||
        [...proposed.disabledProviders].sort().join(',') !== [...e.value.disabledProviders].sort().join(','))) throw fail();
  return e;
}

function ManagedActions({ state, running, grants, actor }: { state:State; running:Values; grants:Set<string>; actor:string }) {
  const [values,setValues] = useState<Values>(running);
  const [ids,setIds] = useState(running.disabledProviders.join(', '));
  const [rollback,setRollback] = useState('');
  const intent = useRef<{action:Action; body:Intent} | null>(null);
  const tx = useAction<ReturnType<typeof lifecycleEvent>>();
  const disabled = providersInput(ids);
  const can = (op:Action) => grants.has('installation.configuration.'+op);
  function perform(action:Action, sourceVersion:number, proposed:Values|null) {
    const previous = intent.current;
    const body = previous && previous.action === action && previous.body.sourceVersion === sourceVersion &&
      JSON.stringify(previous.body.proposed) === JSON.stringify(proposed) ? previous.body :
      {version:1 as const,operation:crypto.randomUUID(),expectedBase:state.baseRevision,expectedVersion:state.version,sourceVersion,proposed};
    intent.current = {action,body};
    void tx.run(request => request(route+action,value => lifecycleReceipt(value,action,body,actor),{method:'POST',body}));
  }
  const source = state.latest?.action === 'stage' ? state.latest : null;
  const selectedVersion = /^(0|[1-9][0-9]*)$/.test(rollback) ? Number(rollback) : NaN;
  return <div className="stack">
    {can('stage') && <fieldset disabled={tx.busy}><legend>Stage managed startup settings</legend>
      {switches.map(field => <label key={field}><input type="checkbox" checked={values[field]}
        onChange={e => setValues({...values,[field]:e.target.checked})}/>{{admissionEnabled:'Allow admission',dispatchEnabled:'Allow dispatch',publicationEnabled:'Allow publication'}[field]}</label>)}
      <label>Managed disabled providers<input value={ids} onChange={e => setIds(e.target.value)} maxLength={4352}/></label>
      <Confirm label="Stage settings" disabled={!disabled} action={() => {if (disabled) perform('stage',0,{admissionEnabled:values.admissionEnabled,dispatchEnabled:values.dispatchEnabled,publicationEnabled:values.publicationEnabled,disabledProviders:disabled});}}>
        <p>Record these settings at expected version {state.version} for a later activation.</p>
        <Facts data={{...values,disabledProviders:disabled}}/>
      </Confirm>
    </fieldset>}
    {can('activate') && source && <Confirm label="Activate staged settings" disabled={tx.busy} action={() => perform('activate',source.version,null)}>
      <p>Select staged version {source.version} for the next Worker restart.</p><Facts data={source.value}/>
    </Confirm>}
    {can('rollback') && state.selected && <fieldset disabled={tx.busy}><legend>Rollback startup settings</legend>
      <p>Recent rollback versions: {state.rollbackVersions.join(', ')}. Version 0 selects the deployment baseline.</p>
      <label>Prior activation version<input inputMode="numeric" value={rollback} onChange={e => setRollback(e.target.value)}/></label>
      <Confirm label="Select rollback version" disabled={!version(selectedVersion) || selectedVersion >= state.selected.version} action={() => perform('rollback',selectedVersion,null)}>
        <p>Select version {rollback} for the next Worker restart.</p>
      </Confirm>
    </fieldset>}
    <Feedback pending={tx.busy} error={tx.error}/>
    {tx.result && <p role="status">Recorded {tx.result.action} at version {tx.result.version}.</p>}
  </div>;
}

export function ConfigurationLifecycle({ running, grants, actor }: {running:Values; grants:Set<string>; actor:string}) {
  const [open,setOpen] = useState(false);
  const view = useRead(open ? route+'lifecycle' : null,lifecycleState);
  const state = view.data;
  if (!open) return <button type="button" onClick={() => setOpen(true)}>View configuration lifecycle</button>;
  return <section><h3>Configuration lifecycle</h3><button type="button" onClick={() => void view.refetch()}>Refresh lifecycle</button>
    <Feedback error={view.error} pending={view.isFetching}/>
    {!view.error && state && <><Facts data={{owner:state.owner,version:state.version,baseRevision:state.baseRevision,runningRevision:state.runningRevision,
      loadedVersion:state.loadedVersion,selectedVersion:state.selected?.version ?? null}}/>
      {state.selected && <p>{state.selected.version === state.loadedVersion ? 'Selected settings loaded by this Worker.' : 'Selected settings await a Worker restart.'}</p>}
      {state.latest && <><h4>Latest recorded change</h4><Facts data={{action:state.latest.action,actor:state.latest.actor,operation:state.latest.operation,version:state.latest.version}}/></>}
      {state.owner === 'managed' && !view.isFetching && <ManagedActions key={state.version+'-'+state.baseRevision} state={state} running={running} grants={grants} actor={actor}/>}
    </>}
  </section>;
}
