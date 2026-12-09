import { engineeringChanges } from './installation-grants';
export { engineeringChanges, engineeringRead } from './installation-grants';
import { useRef, useState } from 'react';
import { ApiError, digest, record, rows, sameId, uuid, version } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Panel, Table } from '../ui';

const path = '/api/v1/platform/engineering/';
const fail = () => new ApiError(0,'The engineering generation could not be verified.');
const sha = (v:unknown):v is string => digest(v) && v === v.toLowerCase();
const label = (v:unknown):v is string => typeof v === 'string' && v.length <= 512 && v.trim().length > 0 && !/\p{Cc}/u.test(v);
type Action = 'stage'|'activate'|'rollback';
function generation(input:unknown) {
  const g=record(input);
  if (!uuid(g.generation) || !sha(g.revision) || !label(g.profile) || !label(g.routing) || !label(g.execution) ||
      !Array.isArray(g.roles) || !g.roles.every(label)) throw fail();
  const providers=rows(g.providers).map(p=>{
    if (!label(p.id) || !(p.model === null || label(p.model)) || typeof p.enabled !== 'boolean' || !label(p.funding) || !label(p.location)) throw fail();
    return {id:p.id,model:p.model,enabled:p.enabled,funding:p.funding,location:p.location};
  });
  if(new Set(providers.map(p=>p.id)).size!==providers.length) throw fail();
  return {generation:g.generation,revision:g.revision,profile:g.profile,routing:g.routing,execution:g.execution,roles:g.roles,providers};
}
function event(input:unknown) {
  const e=record(input);
  if (!version(e.version) || !e.version || !uuid(e.actor) || !uuid(e.operation) || !uuid(e.generation) || !sha(e.revision) || !sha(e.inventory) ||
      !version(e.sourceVersion) || e.sourceVersion>=e.version ||
      !(e.action==='stage' && e.sourceVersion===0 || e.action==='activate' && e.sourceVersion>0 || e.action==='rollback')) throw fail();
  return {action:e.action,version:e.version,sourceVersion:e.sourceVersion,actor:e.actor,operation:e.operation,generation:e.generation,revision:e.revision,inventory:e.inventory};
}
export function engineeringState(raw:unknown) {
  const s=record(raw);
  const latest=s.latest===null?null:event(s.latest), selected=s.selected===null?null:event(s.selected);
  const generations=rows(s.generations).map(generation), ids=new Set(generations.map(g=>g.generation));
  if (!version(s.version) || !version(s.loadedVersion) || ids.size!==generations.length || ids.size>16 ||
      s.version!==(latest?.version??0) || s.loadedVersion>(selected?.version??0) || selected && (selected.version>s.version || selected.action==='stage') ||
      !Array.isArray(s.rollbackVersions) || !s.rollbackVersions.every((v):v is number=>version(v) && !!selected && v<selected.version) ||
      new Set(s.rollbackVersions).size!==s.rollbackVersions.length) throw fail();
  if(s.owner==='deployment' && !s.version && !ids.size && s.inventory===null && s.defaultGeneration===null && s.runningGeneration===null)
    return {owner:s.owner} as const;
  if (s.owner!=='managed' || !sha(s.inventory) || !uuid(s.defaultGeneration) || !uuid(s.runningGeneration) ||
      !ids.has(s.defaultGeneration) || !ids.has(s.runningGeneration)) throw fail();
  return {owner:s.owner,version:s.version,loadedVersion:s.loadedVersion,inventory:s.inventory,defaultGeneration:s.defaultGeneration,runningGeneration:s.runningGeneration,
    selected,latest,rollbackVersions:s.rollbackVersions,generations} as const;
}
type Managed=Extract<ReturnType<typeof engineeringState>,{owner:'managed'}>;
type Intent={version:1;operation:string;expectedVersion:number;expectedInventory:string;sourceVersion:number;generation:string|null};
export function engineeringReceipt(raw:unknown,action:Action,intent:Intent,actor:string,state:Managed) {
  const e=event(raw), approved=state.generations.find(g=>sameId(g.generation,e.generation));
  if (!approved || approved.revision!==e.revision || e.version!==intent.expectedVersion+1 || e.inventory!==intent.expectedInventory ||
      !sameId(e.operation,intent.operation) || !sameId(e.actor,actor) || e.action!==action || e.sourceVersion!==intent.sourceVersion ||
      action==='stage' && !sameId(e.generation,intent.generation) ||
      action==='activate' && !sameId(e.generation,state.latest?.generation) ||
      action==='rollback' && !intent.sourceVersion && !sameId(e.generation,state.defaultGeneration)) throw fail();
  return e;
}
function GenerationSelection({state,grants,actor}:{state:Managed;grants:Set<string>;actor:string}) {
  const [choice,setChoice]=useState(''), [rollback,setRollback]=useState('');
  const prior=useRef<{action:Action;body:Intent}|null>(null);
  const tx=useAction<ReturnType<typeof event>>();
  const catalog=state.generations.find(g=>g.generation===choice);
  const stage=state.latest?.action==='stage' && state.latest.inventory===state.inventory ? state.latest:null;
  function send(action:Action,sourceVersion:number,id:string|null) {
    const old=prior.current;
    const body=old && old.action===action && old.body.sourceVersion===sourceVersion && old.body.generation===id ? old.body :
      {version:1 as const,operation:crypto.randomUUID(),expectedVersion:state.version,expectedInventory:state.inventory,sourceVersion,generation:id};
    prior.current={action,body};
    void tx.run(request=>request(path+action,value=>engineeringReceipt(value,action,body,actor,state),{method:'POST',body}));
  }
  return <>
    <label>Approved engineering generation<select value={choice} onChange={e=>setChoice(e.target.value)}>
      <option value="">Select a generation</option>{state.generations.map(g=><option key={g.generation} value={g.generation}>{g.profile} · {g.generation}</option>)}
    </select></label>
    {catalog && <><Facts data={{revision:catalog.revision,routing:catalog.routing,execution:catalog.execution,roles:catalog.roles}}/>
      <Table caption="Generation providers" data={catalog.providers} columns={[{key:'id'},{key:'model'},{key:'enabled'},{key:'funding'},{key:'location'}]}/>
      {grants.has(engineeringChanges[0]!) && <Confirm label="Stage engineering generation" disabled={tx.busy} action={()=>send('stage',0,catalog.generation)}>
        <p>Record generation {catalog.generation} at revision {catalog.revision} as a candidate for activation.</p>
      </Confirm>}</>}
    {stage && grants.has(engineeringChanges[1]!) && <Confirm label="Activate engineering generation" disabled={tx.busy} action={()=>send('activate',stage.version,null)}>
      <p>Select version {stage.version}, generation {stage.generation}, for the next Worker restart.</p>
    </Confirm>}
    {state.selected && grants.has(engineeringChanges[2]!) && <><label>Engineering rollback version<select value={rollback} onChange={e=>setRollback(e.target.value)}>
      <option value="">Select a prior version</option>{state.rollbackVersions.map(v=><option value={v} key={v}>{v===0?'0 · Deployment default':v}</option>)}
    </select></label><Confirm label="Roll back engineering generation" disabled={tx.busy || !rollback} action={()=>send('rollback',Number(rollback),null)}>
      <p>Use version {rollback} on the next Worker restart.</p></Confirm></>}
    <Feedback pending={tx.busy} error={tx.error}/>
  </>;
}
export function EngineeringGenerations({grants,actor}:{grants:Set<string>;actor:string}) {
  const view=useRead(path+'generations',engineeringState);
  if(view.error instanceof ApiError && [401,403,404].includes(view.error.status)) return null;
  const state=view.data;
  return <Panel title="Engineering generations"><Feedback pending={view.isFetching} error={view.error}/>
    {!view.error && state?.owner==='deployment' && <p>The deployment owns engineering configuration.</p>}
    {!view.error && state?.owner==='managed' && <>
      <Facts data={{inventory:state.inventory,version:state.version,defaultGeneration:state.defaultGeneration,runningGeneration:state.runningGeneration,loadedVersion:state.loadedVersion}}/>
      {state.selected && <p>{state.selected.version===state.loadedVersion?'Selected engineering generation is loaded.':'Selected engineering generation awaits Worker restart.'}</p>}
      {state.latest && <Facts data={{latestAction:state.latest.action,actor:state.latest.actor,operation:state.latest.operation,selectedGeneration:state.selected?.generation??null}}/>}
      <button type="button" onClick={()=>void view.refetch()}>Refresh engineering generations</button>
      {!view.isFetching && <GenerationSelection key={state.version+'-'+state.inventory} state={state} grants={grants} actor={actor}/>}
    </>}
  </Panel>;
}

export { event as generationEvent };
