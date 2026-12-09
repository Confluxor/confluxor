import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { ConfigurationLifecycle, lifecycleActions, lifecycleEvent, lifecycleReceipt, lifecycleState } from '../src/pages/configuration-lifecycle';
import { installationGrants } from '../src/pages/installation';
import { pendingResponse } from './pending-response';

const actor='00000000-0000-0000-0000-000000000001', op='00000000-0000-0000-0000-000000000002';
const base='a'.repeat(64), next='b'.repeat(64);
const values={admissionEnabled:true,dispatchEnabled:true,publicationEnabled:false,disabledProviders:['prior']};
const empty={owner:'managed',version:0,loadedVersion:0,baseRevision:base,runningRevision:base,selected:null,latest:null,rollbackVersions:[]};
const event={version:1,operation:op,actor,action:'stage',sourceVersion:0,baseRevision:base,value:{...values,revision:next}};
const activation={...event,version:2,action:'activate',sourceVersion:1};
const active={...empty,version:2,latest:activation,selected:activation,rollbackVersions:[0]};
const all=lifecycleActions.map(s => 'installation.configuration.'+s);
const reply=(v:unknown,status=200)=>new Response(JSON.stringify(v),{status});
afterEach(()=>{cleanup();vi.restoreAllMocks();});
function fixture(fetch:typeof globalThis.fetch,grants=all) {
  vi.spyOn(globalThis,'fetch').mockImplementation(fetch);
  const lifetime=new AbortController();
  const boundary=createScope('test','',vi.fn(),lifetime.signal);
  const tree=render(<DataScope scope={boundary.scope}><ConfigurationLifecycle grants={new Set(grants)} actor={actor} running={values}/></DataScope>);
  fireEvent.click(screen.getByRole('button',{name:'View configuration lifecycle'}));
  return {tree,lifetime};
}
function confirm(label:string) {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  const button=screen.getByRole('button',{name:label});
  fireEvent.click(button);
  const dialog=button.nextElementSibling as HTMLDialogElement;
  fireEvent.click(within(dialog).getByText('Confirm'));
}
it('persists only the confirmed stage with exact expected deployment, values and operation',async()=>{
  const payloads:Record<string,unknown>[]=[];
  fixture(async(input,init)=>{
    if(String(input).endsWith('/lifecycle'))return reply(empty);
    expect(String(input)).toMatch(/\/stage$/);
    const req=JSON.parse(String(init?.body));payloads.push(req);
    return reply({...event,operation:req.operation,value:{...req.proposed,revision:next}},201);
  });
  await screen.findByText('Stage managed startup settings');
  fireEvent.click(screen.getByLabelText('Allow admission'));
  fireEvent.change(screen.getByLabelText('Managed disabled providers'),{target:{value:'/unqualified'}});
  expect((screen.getByText('Stage settings',{selector:'button'}) as HTMLButtonElement).disabled).toBe(true);
  fireEvent.change(screen.getByLabelText('Managed disabled providers'),{target:{value:'a,b,catalog:team/fixture'}});
  confirm('Stage settings');
  await waitFor(()=>expect(payloads).toHaveLength(1));
  expect(payloads[0]).toEqual({version:1,expectedVersion:0,expectedBase:base,sourceVersion:0,operation:expect.any(String),proposed:{...values,admissionEnabled:false,disabledProviders:['a','b','catalog:team/fixture']}});
});
it('replays identical ambiguous operations and uses a new identity after an explicit edit',async()=>{
  const seen:string[]=[];
  fixture(async(input,init)=>{
    if(String(input).endsWith('/lifecycle'))return reply(empty);
    seen.push(JSON.parse(String(init?.body)).operation);return reply({},503);
  });
  await screen.findByText('Stage managed startup settings');
  confirm('Stage settings');await screen.findByRole('alert');confirm('Stage settings');
  await waitFor(()=>expect(seen).toHaveLength(2));await screen.findByRole('alert');
  fireEvent.click(screen.getByLabelText('Allow dispatch'));confirm('Stage settings');
  await waitFor(()=>expect(seen).toHaveLength(3));expect(seen[0]).toBe(seen[1]);expect(seen[2]).not.toBe(seen[1]);
});
it('activates the verified staged version and reconciles a pending and loaded worker selection',async()=>{
  let state:unknown={...empty,version:1,latest:event};
  fixture(async(input,init)=>{
    if(String(input).endsWith('/lifecycle'))return reply(state);
    const req=JSON.parse(String(init?.body));expect(req).toMatchObject({expectedBase:base,expectedVersion:1,sourceVersion:1,proposed:null});
    const selected={...activation,operation:req.operation};state={...active,selected,latest:selected};return reply(selected);
  },['installation.configuration.activate']);
  await screen.findByText('Activate staged settings',{selector:'button'});confirm('Activate staged settings');
  await screen.findByText('Selected settings await a Worker restart.');
  state={...active,runningRevision:next,loadedVersion:2};fireEvent.click(screen.getByText('Refresh lifecycle'));
  await screen.findByText('Selected settings loaded by this Worker.');
  expect(screen.queryByText('Stage managed startup settings')).toBeNull();
});
it('selects an explicit previous version and guards invalid selections',async()=>{
  const seen:unknown[]=[];
  fixture(async(input,init)=>{
    if(String(input).endsWith('/lifecycle'))return reply(active);
    const req=JSON.parse(String(init?.body));seen.push(req);return reply({...event,version:3,action:'rollback',operation:req.operation});
  },['installation.configuration.rollback']);
  const previous=await screen.findByLabelText('Prior activation version');
  fireEvent.change(previous,{target:{value:'2'}});
  expect((screen.getByRole('button',{name:'Select rollback version'}) as HTMLButtonElement).disabled).toBe(true);
  fireEvent.change(previous,{target:{value:'0'}});confirm('Select rollback version');
  await waitFor(()=>expect(seen).toHaveLength(1));expect(seen[0]).toMatchObject({sourceVersion:0,expectedVersion:2,proposed:null});
});
it('fails closed on read failure, grant withdrawal and unmanaged ownership',async()=>{
  let state:unknown={...empty,owner:'deployment'};
  fixture(async()=>reply(state));await screen.findByText('deployment');
  expect(screen.queryByText('Stage managed startup settings')).toBeNull();
  state=null;fireEvent.click(screen.getByText('Refresh lifecycle'));await screen.findByRole('alert');
  expect(screen.queryByText('deployment')).toBeNull();
  const declared=all.map(operation=>({operation,scope:'installation',revision:base}));
  expect(installationGrants({principal:actor,identityKind:'user',authorizationVersion:1,workspace:null,installationGrants:declared},actor).size).toBe(0);
});
it('cancels an in-flight write after scope withdrawal',async()=>{
  const delayed=pendingResponse();let signal:AbortSignal|null|undefined;
  const {lifetime,tree}=fixture(async(input,init)=>{
    if(String(input).endsWith('/lifecycle'))return reply(empty);
    signal=init?.signal;return delayed.promise;
  });
  await screen.findByText('Stage managed startup settings');confirm('Stage settings');await waitFor(()=>expect(signal).toBeTruthy());
  act(()=>{lifetime.abort();tree.unmount();});delayed.resolve(reply(event));expect(signal?.aborted).toBe(true);
});
it.each([{version:-1},{operation:''},{actor:''},{baseRevision:'A'.repeat(64)},{sourceVersion:-1},{sourceVersion:1},{action:'other'},
  {action:'activate'},{value:{...event.value,disabledProviders:null}},{value:{...event.value,disabledProviders:['a','a']}},
  {value:{...event.value,disabledProviders:['/bad-start']}},{value:{...event.value,revision:''}},
  ...['admissionEnabled','dispatchEnabled','publicationEnabled'].map(key=>({value:{...event.value,[key]:0}}))
])('rejects invalid lifecycle events %#',changes=>expect(()=>lifecycleEvent({...event,...changes})).toThrow());
it.each([{owner:'unknown'},{version:1},{loadedVersion:-1},{loadedVersion:1},{baseRevision:'bad'},{runningRevision:'bad'},{rollbackVersions:null},
  {rollbackVersions:[0]},{...active,rollbackVersions:[0,0]},{...active,rollbackVersions:[3]},{...active,selected:event},
  {...active,version:1,latest:event},{...active,owner:'deployment'},{owner:'deployment',runningRevision:next}])('rejects inconsistent lifecycle state %#',
  changes=>expect(()=>lifecycleState({...empty,...changes})).toThrow());
it.each([{version:2},{operation:actor},{actor:op},{action:'rollback'},{baseRevision:next},{value:{...event.value,admissionEnabled:false}},
  {value:{...event.value,disabledProviders:[]}}, {version:3,sourceVersion:1,action:'rollback'}])('rejects a receipt for any other exact intent %#',
  changes=>expect(()=>lifecycleReceipt({...event,...changes},'stage',{version:1,operation:op,expectedBase:base,expectedVersion:0,sourceVersion:0,proposed:values},actor)).toThrow());
