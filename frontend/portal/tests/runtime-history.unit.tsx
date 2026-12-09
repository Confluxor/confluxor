import {cleanup,fireEvent,render,screen,within} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {createScope,DataScope} from '../src/session';
import {installationGrants} from '../src/pages/installation';
import {RuntimeHistory,runtimeGrant,runtimeHistory} from '../src/pages/runtime-history';
const ts='2026-12-09T08:05:00Z';
const sample={observedAtUtc:ts,cpuCores:1.25,residentBytes:1048576,queued:0,running:null,reconciliation:3};
const group={operation:'Candidate',samples:2,minMs:.25,maxMs:1.5,sumMs:1.75,p50Ms:.25,p95Ms:1.5,p99Ms:1.5,
  coverage:'Retained completed spans',smallSample:true};
const raw={state:'retained',sampleIntervalSeconds:5,samples:[sample],timings:[group]};
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it.each([{state:'wrong'},{state:1},{state:'unavailable'},{state:'unavailable',sampleIntervalSeconds:null},
  {state:'awaiting-sample'},{sampleIntervalSeconds:0},{sampleIntervalSeconds:0.5},{sampleIntervalSeconds:'5'},
  {samples:[]},{samples:null},{samples:[{...sample,observedAtUtc:"2026-12-09T08:05:00.0000002Z"},{...sample,observedAtUtc:"2026-12-09T08:05:00.0000001Z"}]},{samples:[sample,{...sample,observedAtUtc:'2026-12-08T10:00:00Z'}]},
  {samples:Array.from({length:61},(_,n)=>({...sample,observedAtUtc:new Date(Date.parse(ts)+n*1000).toISOString()}))}])
('rejects an ambiguous sampler state, clock or excessive retention %#',fields=>expect(()=>runtimeHistory({...raw,...fields})).toThrow());
it.each([{observedAtUtc:1},{observedAtUtc:'unknown'},{observedAtUtc:'2026-02-30T08:05:00Z'},
  {observedAtUtc:'2026-99-00T00:00:00Z'},{cpuCores:Infinity},{cpuCores:-1},{cpuCores:'1'},{queued:1.4},
  {residentBytes:Number.MAX_SAFE_INTEGER+1},{running:undefined},{reconciliation:-1}])
('rejects unverifiable measurement %#',change=>expect(()=>runtimeHistory({...raw,samples:[{...sample,...change}]})).toThrow());
it('preserves fractional cores, exact zero, missing measurements and only the approved dimensions',()=>{
  expect(runtimeHistory({...raw,samples:[{...sample,tenant:'hidden',cpuCores:null}]}).samples).toEqual([{...sample,cpuCores:null}]);
  expect(runtimeHistory(raw).samples).toEqual([sample]);
  const frozen=[sample,{...sample,observedAtUtc:'2026-12-09T08:05:00.0000000+00:00'}, {...sample,observedAtUtc:'2026-12-09T08:05:00.0000001Z'}];
  expect(runtimeHistory({...raw,samples:frozen}).samples).toEqual(frozen);
  for(const [state,sampleIntervalSeconds] of [['unavailable',null],['awaiting-sample',10]])expect(runtimeHistory({state,sampleIntervalSeconds,samples:[],timings:[]}).samples).toEqual([]);
});
it.each([{operation:1},{operation:'tenant-name'},{samples:0},{samples:'2'},{samples:2.5},{coverage:'all'},{smallSample:false},
  {p95Ms:null},{minMs:1},{p50Ms:2},{p95Ms:2},{p99Ms:2},{sumMs:1},{samples:1}])
('rejects inconsistent or unscoped completed operation timings %#',change=>
  expect(()=>runtimeHistory({...raw,timings:[{...group,...change}]})).toThrow());
it('retains exact known singletons, suppresses unavailable groups and rejects duplicates',()=>{
  const singleton={...group,samples:1,minMs:0,p50Ms:0,p95Ms:0,p99Ms:0,maxMs:0,sumMs:0};
  expect(runtimeHistory({...raw,timings:[singleton]}).timings).toEqual([singleton]);
  expect(()=>runtimeHistory({...raw,timings:[{...singleton,sumMs:1}]})).toThrow();
  expect(()=>runtimeHistory({...raw,timings:[group,group]})).toThrow();
  expect(()=>runtimeHistory({...raw,state:'unavailable',sampleIntervalSeconds:null,samples:[]})).toThrow();
  expect(runtimeHistory({...raw,state:'awaiting-sample',samples:[]}).timings).toEqual([group]);
  expect(runtimeHistory({...raw,timings:[]}).timings).toEqual([]);
});
it('requires both current runtime and observability grants and one coherent revision',()=>{
  const actor='10000000-0000-0000-0000-000000000011';
  const grant=(op:string,r='a')=>({operation:op,revision:r.repeat(64),scope:'installation'});
  const grants=(installationGrants:unknown[])=>({principal:actor,identityKind:'user',workspace:null,authorizationVersion:1,installationGrants});
  expect(installationGrants(grants([grant(runtimeGrant)]),actor).has(runtimeGrant)).toBe(false);
  expect(installationGrants(grants([grant(runtimeGrant),grant('installation.observability.read','b')]),actor).has(runtimeGrant)).toBe(false);
  expect(installationGrants(grants([grant(runtimeGrant),grant('installation.observability.read')]),actor).has(runtimeGrant)).toBe(true);
});
it('renders authoritative units and missing samples then removes prior charts after denial or sampler loss',async()=>{
  let page:unknown=raw;let code=200;
  vi.spyOn(globalThis,'fetch').mockImplementation(async input=>{
    expect(new URL(String(input)).pathname).toBe('/api/v1/platform/runtime');
    return new Response(JSON.stringify(page),{status:code});
  });
  const {scope}=createScope('fixture','',()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><RuntimeHistory/></DataScope>);
  const refresh=()=>fireEvent.click(screen.getByRole('button',{name:'Refresh runtime history'}));
  await screen.findByText('1 retained sample. Sampling interval 5 seconds.');
  expect(within(screen.getByRole('table',{name:'Retained operation durations in milliseconds'})).getByText('Retained completed spans')).toBeTruthy();
  fireEvent.change(screen.getByLabelText('Runtime refresh interval'),{target:{value:'0'}});
  fireEvent.click(screen.getByText('Process CPU usage data and accessible chart alternative'));
  expect(within(screen.getByRole('table',{name:'Process CPU usage (cores)'})).getByText('1.25')).toBeTruthy();
  fireEvent.change(screen.getByLabelText('Runtime measure'),{target:{value:'running'}});
  expect(within(screen.getByRole('table',{name:'Running jobs (jobs)'})).getAllByText('Unavailable')).toHaveLength(2);
  fireEvent.change(screen.getByLabelText('Runtime measure'),{target:{value:'queued'}});
  expect(within(screen.getByRole('table',{name:'Queued jobs (jobs)'})).getByText('0')).toBeTruthy();
  page={state:'awaiting-sample',sampleIntervalSeconds:5,samples:[],timings:[group]};refresh();await screen.findByText(/Waiting for the first runtime sample/);
  page={state:'unavailable',sampleIntervalSeconds:null,samples:[],timings:[]};refresh();await screen.findByText('Runtime sampling is unavailable for this installation.');
  page=raw;refresh();await screen.findByLabelText('Runtime measure');code=403;refresh();await screen.findByRole('alert');
  expect(screen.queryByLabelText('Runtime measure')).toBeNull();
});
