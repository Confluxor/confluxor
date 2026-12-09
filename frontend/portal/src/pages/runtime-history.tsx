import {useState} from 'react';
import {ApiError,record,rows} from '../api';
import {useRead} from '../session';
import {Feedback,Panel,Series,Table} from '../ui';

export const runtimeGrant='installation.runtime.read';
const route='/api/v1/platform/runtime';
const metrics={
  cpuCores:{title:'Process CPU usage',unit:'cores'},
  residentBytes:{title:'Resident memory',unit:'bytes'},
  queued:{title:'Queued jobs',unit:'jobs'},
  running:{title:'Running jobs',unit:'jobs'},
  reconciliation:{title:'Jobs awaiting reconciliation',unit:'jobs'},
} as const;
type Metric=keyof typeof metrics;
const invalid=()=>new ApiError(0,'Installation runtime samples could not be verified.');
const stamp=(value:unknown):value is string=>{
  if(typeof value!=='string' || !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(value))return false;
  const time=Date.parse(value);
  return Number.isFinite(time) && new Date(time).toISOString().slice(0,19)===value.slice(0,19);
};
function measured(raw:unknown,integral:boolean){
  if(raw===null)return null;
  if(typeof raw!=='number' || !Number.isFinite(raw) || raw<0 || integral && !Number.isSafeInteger(raw))throw invalid();
  return raw;
}
const operations=new Set('Admission WorkerExecution WorkerAcquisition Routing Stage ProviderAcquisition Inference ContextAssembly ContextRetrieval ManagedTool Verification Candidate IndependentReview Settlement Reconciliation PublicationPreparation Recovery'.split(' '));
function timingGroups(raw:unknown){
  const seen=new Set<string>();
  return rows(raw).map(row=>{
    const {operation,samples,coverage,smallSample}=row;
    if(typeof operation!=='string' || !operations.has(operation) || seen.has(operation) || typeof samples!=='number' ||
      !Number.isSafeInteger(samples) || samples<1 || smallSample!==(samples<20) || coverage!=='Retained completed spans')throw invalid();
    seen.add(operation);
    const measure=(name:string)=>{
      const value=measured(row[name],false);if(value===null)throw invalid();return value;
    };
    const minMs=measure('minMs'),maxMs=measure('maxMs'),sumMs=measure('sumMs');
    const p50Ms=measure('p50Ms'),p95Ms=measure('p95Ms'),p99Ms=measure('p99Ms');
    if(minMs>p50Ms || p50Ms>p95Ms || p95Ms>p99Ms || p99Ms>maxMs || sumMs<maxMs ||
      samples===1 && (minMs!==maxMs || sumMs!==maxMs))throw invalid();
    return {operation,samples,minMs,p50Ms,p95Ms,p99Ms,maxMs,sumMs,smallSample,coverage};
  });
}
export function runtimeHistory(raw:unknown){
  const page=record(raw);
  const {state,sampleIntervalSeconds}=page;
  if(!['unavailable','awaiting-sample','retained'].includes(String(state)) || typeof state!=='string' ||
    (state==='unavailable'?sampleIntervalSeconds!==null:typeof sampleIntervalSeconds!=='number' || !Number.isSafeInteger(sampleIntervalSeconds) || sampleIntervalSeconds<1))
    throw invalid();
  let previous='';
  const samples=rows(page.samples).map(row=>{
    const {observedAtUtc}=row;
    if(!stamp(observedAtUtc))throw invalid();
    const fraction=/\.(\d+)/.exec(observedAtUtc)?.[1]??'';
    const instant=observedAtUtc.slice(0,19)+'.'+fraction.padEnd(7,'0');
    if(instant<previous)throw invalid();
    previous=instant;
    return {observedAtUtc,cpuCores:measured(row.cpuCores,false),residentBytes:measured(row.residentBytes,true),
      queued:measured(row.queued,true),running:measured(row.running,true),reconciliation:measured(row.reconciliation,true)};
  });
  if(samples.length>60 || (state==='retained')!==(samples.length>0))throw invalid();
  const timings=timingGroups(page.timings);
  if(state==='unavailable' && timings.length)throw invalid();
  return {state,sampleIntervalSeconds,samples,timings};
}
export function RuntimeHistory(){
  const [metric,setMetric]=useState<Metric>('cpuCores');
  const [refresh,setRefresh]=useState(60);
  const view=useRead(route,runtimeHistory,{poll:refresh*1000});
  const page=view.error?undefined:view.data;
  return <Panel title="Installation runtime history" actions={<button type="button" onClick={()=>void view.refetch()}>Refresh runtime history</button>}>
    <label>Runtime refresh interval<select value={refresh} onChange={e=>setRefresh(Number(e.target.value))}>
      <option value={0}>Manual</option><option value={15}>15 seconds</option><option value={60}>60 seconds</option>
    </select></label>
    <Feedback error={view.error} pending={view.isPending}/>
    {page?.state==='unavailable' && <p>Runtime sampling is unavailable for this installation.</p>}
    {page?.state==='awaiting-sample' && <p>Waiting for the first runtime sample. Sampling interval {String(page.sampleIntervalSeconds)} seconds.</p>}
    {page?.state==='retained' && <>
      <p>{page.samples.length} retained {page.samples.length===1?'sample':'samples'}. Sampling interval {String(page.sampleIntervalSeconds)} seconds.</p>
      <label>Runtime measure<select value={metric} onChange={event=>setMetric(event.target.value as Metric)}>
        {(Object.keys(metrics) as Metric[]).map(key=><option key={key} value={key}>{metrics[key].title}</option>)}</select></label>
      <Series title={metrics[metric].title} unit={metrics[metric].unit}
        points={page.samples.map(s=>({label:s.observedAtUtc,value:s[metric]}))}/>
    </>}
    {page && page.state!=='unavailable' && (page.timings.length ?
      <Table caption="Retained operation durations in milliseconds" data={page.timings} columns={[
        {key:'operation'},{key:'samples'},{key:'minMs',title:'Minimum (ms)'},{key:'p50Ms',title:'p50 (ms)'},
        {key:'p95Ms',title:'p95 (ms)'},{key:'p99Ms',title:'p99 (ms)'},{key:'maxMs',title:'Maximum (ms)'},
        {key:'sumMs',title:'Total (ms)'},{key:'smallSample',title:'Small sample'},{key:'coverage'}]}/>:
      <p>No retained completed operation timings are available.</p>)}
  </Panel>;
}
