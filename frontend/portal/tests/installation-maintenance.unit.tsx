import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { InstallationAdministration, useInstallation } from '../src/pages/installation';
import { InstallationMaintenance, maintenanceReceipt, maintenanceState } from '../src/pages/installation-maintenance';
import { pendingResponse } from './pending-response';

const route='/api/v1/platform/configuration/maintenance', activate='installation.configuration.activate';
const closed={admissionEnabled:false,dispatchEnabled:false,publicationEnabled:false};
const idle={enabled:false,epoch:4,activeLeases:0,unresolvedDispatches:2};
const held={...idle,enabled:true,epoch:5};
const read=(state:unknown)=>({status:'Read',state,reason:null});
const reply=(value:unknown,status=200)=>new Response(JSON.stringify(value),{status});
afterEach(()=>{cleanup();vi.restoreAllMocks();});
function fixture(fetch:typeof globalThis.fetch,{grants=[activate],running=closed}:{grants?:string[];running?:typeof closed}={}) {
  const network=vi.spyOn(globalThis,'fetch').mockImplementation(fetch);
  const lifetime=new AbortController();
  const boundary=createScope('test','',vi.fn(),lifetime.signal);
  const tree=render(<DataScope scope={boundary.scope}><InstallationMaintenance grants={new Set(grants)} running={running}/></DataScope>);
  expect(network).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button',{name:'View Build maintenance'}));
  return {tree,lifetime};
}
function confirm(label:string) {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
  const button=screen.getByRole('button',{name:label});
  fireEvent.click(button);
  fireEvent.click(within(button.nextElementSibling as HTMLDialogElement).getByText('Confirm'));
}
const disabled=(label:string)=>(screen.getByRole('button',{name:label}) as HTMLButtonElement).disabled;

it('mounts in the installation configuration with the current grants and running settings',async()=>{
  const principal='10000000-0000-0000-0000-000000000001', revision='b'.repeat(64);
  const installationGrants=['installation.configuration.read',activate].map(operation=>({operation,scope:'installation',revision}));
  const session={canReadIdentity:true,principal,secret:'fixture',life:new AbortController()};
  function Page() {
    const access=useInstallation(session);
    return access ? <InstallationAdministration access={access}/> : null;
  }
  vi.spyOn(globalThis,'fetch').mockImplementation(async input=>{
    const path=new URL(String(input)).pathname;
    if(path===route)return reply(read(idle));
    return path.endsWith('/configuration') ? reply({owner:'deployment',revision,...closed,dispatchEnabled:true,disabledProviders:[],restartRequired:true}) :
      reply({principal,identityKind:'user',authorizationVersion:1,workspace:null,installationGrants});
  });
  render(<Page/>);
  fireEvent.click(await screen.findByRole('button',{name:'View Build maintenance'}));
  await screen.findByText(/Close admission, dispatch and publication/);
  expect(disabled('Begin maintenance')).toBe(true);
});
it('begins and ends maintenance with the observed epoch, a new operation and no other field',async()=>{
  let state=idle;
  const sent:Record<string,unknown>[]=[];
  fixture(async(input,init)=>{
    expect(new URL(String(input)).pathname).toBe(route);
    if(init?.method!=='POST')return reply(read(state));
    const body=JSON.parse(String(init.body));sent.push(body);
    state={...state,enabled:body.enabled,epoch:state.epoch+1};
    return reply({status:'Applied',state,reason:null});
  });
  await screen.findByRole('button',{name:'Begin maintenance'});
  expect(screen.queryByRole('button',{name:'End maintenance'})).toBeNull();
  confirm('Begin maintenance');
  await screen.findByRole('button',{name:'End maintenance'});
  expect(screen.queryByRole('button',{name:'Begin maintenance'})).toBeNull();
  confirm('End maintenance');
  await screen.findByRole('button',{name:'Begin maintenance'});
  expect(sent).toEqual([{version:1,operation:expect.any(String),expectedEpoch:4,enabled:true},
    {version:1,operation:expect.any(String),expectedEpoch:5,enabled:false}]);
  expect(sent[0]!.operation).not.toBe(sent[1]!.operation);
  expect(screen.getByText(/Restart the Worker/)).toBeTruthy();
});
it('shows the state without any change control to a reader without the activation grant',async()=>{
  fixture(async()=>reply(read(idle)),{grants:['installation.configuration.read','installation.configuration.stage']});
  await screen.findByText('Unresolved Dispatches');
  expect(screen.queryByRole('button',{name:'Begin maintenance'})).toBeNull();
  expect(screen.queryByRole('button',{name:'End maintenance'})).toBeNull();
});
it('waits for active leases to drain before it begins',async()=>{
  let state={...idle,activeLeases:1};
  fixture(async()=>reply(read(state)));
  await screen.findByText(/active leases/);
  expect(disabled('Begin maintenance')).toBe(true);
  state=idle;fireEvent.click(screen.getByRole('button',{name:'Refresh maintenance'}));
  await waitFor(()=>expect(disabled('Begin maintenance')).toBe(false));
});
it.each(['admissionEnabled','dispatchEnabled','publicationEnabled'])('refuses both changes while %s is open in the running Worker',async field=>{
  const running={...closed,[field]:true};
  fixture(async()=>reply(read(idle)),{running});
  await screen.findByText(/Close admission, dispatch and publication/);
  expect(disabled('Begin maintenance')).toBe(true);
  cleanup();vi.restoreAllMocks();
  fixture(async()=>reply(read(held)),{running});
  await screen.findByText(/Close admission, dispatch and publication/);
  expect(disabled('End maintenance')).toBe(true);
});
it('ends maintenance while historical dispatches remain unresolved',async()=>{
  fixture(async()=>reply(read(held)));
  await screen.findByRole('button',{name:'End maintenance'});
  expect(disabled('End maintenance')).toBe(false);
});
it('retains the operation after an uncertain outcome and renews it for a new epoch',async()=>{
  let state=idle;
  const seen:{operation:string;expectedEpoch:number}[]=[];
  fixture(async(_,init)=>{
    if(init?.method!=='POST')return reply(read(state));
    seen.push(JSON.parse(String(init.body)));return reply({},503);
  });
  await screen.findByRole('button',{name:'Begin maintenance'});
  confirm('Begin maintenance');await screen.findByRole('alert');
  confirm('Begin maintenance');await waitFor(()=>expect(seen).toHaveLength(2));await screen.findByRole('alert');
  state={...idle,epoch:6};fireEvent.click(screen.getByRole('button',{name:'Refresh maintenance'}));
  await screen.findByText('6');
  confirm('Begin maintenance');await waitFor(()=>expect(seen).toHaveLength(3));
  expect(seen[1]).toEqual(seen[0]);
  expect(seen[2]!.expectedEpoch).toBe(6);expect(seen[2]!.operation).not.toBe(seen[0]!.operation);
});
it('reports a refused change and keeps the recorded state',async()=>{
  fixture(async(_,init)=>init?.method==='POST'?reply({status:'Conflict',state:held,reason:null},409):reply(read(idle)));
  await screen.findByRole('button',{name:'Begin maintenance'});confirm('Begin maintenance');
  expect((await screen.findByRole('alert')).textContent).toMatch(/Stale revision or conflicting state/);
  expect(screen.getByRole('button',{name:'Begin maintenance'})).toBeTruthy();
});
it('closes an open confirmation when the recorded epoch moves instead of offering the opposite change',async()=>{
  let state=idle;
  const sent:unknown[]=[];
  fixture(async(_,init)=>{
    if(init?.method==='POST'){sent.push(init.body);return reply({},503);}
    return reply(read(state));
  });
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  fireEvent.click(await screen.findByRole('button',{name:'Begin maintenance'}));
  expect(screen.getByRole('dialog').textContent).toMatch(/Begin maintenance at epoch 4/);
  state=held;fireEvent.click(screen.getByRole('button',{name:'Refresh maintenance'}));
  await screen.findByRole('button',{name:'End maintenance'});
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(sent).toEqual([]);
});
it('offers no further change until the recorded state is read again',async()=>{
  const delayed=pendingResponse();let applied=false;
  fixture(async(_,init)=>{
    if(init?.method==='POST'){applied=true;return reply({status:'Applied',state:held,reason:null});}
    return applied?delayed.promise:reply(read(idle));
  });
  await screen.findByRole('button',{name:'Begin maintenance'});confirm('Begin maintenance');
  await screen.findByText(/Maintenance began at epoch 5/);
  expect(disabled('Begin maintenance')).toBe(true);
  delayed.resolve(reply(read(held)));
  await screen.findByRole('button',{name:'End maintenance'});
  expect(disabled('End maintenance')).toBe(false);
});
it('drops the success message once the recorded state has moved on',async()=>{
  let state=idle;
  fixture(async(_,init)=>{
    if(init?.method!=='POST')return reply(read(state));
    state=held;return reply({status:'Applied',state,reason:null});
  });
  await screen.findByRole('button',{name:'Begin maintenance'});confirm('Begin maintenance');
  await screen.findByRole('button',{name:'End maintenance'});
  expect(screen.getByText(/Maintenance began at epoch 5/)).toBeTruthy();
  state={...idle,epoch:6};fireEvent.click(screen.getByRole('button',{name:'Refresh maintenance'}));
  await screen.findByRole('button',{name:'Begin maintenance'});
  expect(screen.queryByText(/Maintenance began/)).toBeNull();
});
it('reports no success when the receipt does not match the requested change',async()=>{
  fixture(async(_,init)=>init?.method==='POST'?reply({status:'Applied',state:{...held,epoch:6},reason:null}):reply(read(idle)));
  await screen.findByRole('button',{name:'Begin maintenance'});confirm('Begin maintenance');
  await screen.findByRole('alert');
  expect(screen.queryByText(/Maintenance (began|ended)/)).toBeNull();
});
it('ends maintenance while a lease is still recorded',async()=>{
  fixture(async()=>reply(read({...held,activeLeases:1})));
  await screen.findByRole('button',{name:'End maintenance'});
  expect(disabled('End maintenance')).toBe(false);
});
it('hides the state when a later read fails',async()=>{
  let status=200;
  fixture(async()=>reply(read(idle),status));
  await screen.findByRole('button',{name:'Begin maintenance'});
  status=503;fireEvent.click(screen.getByRole('button',{name:'Refresh maintenance'}));await screen.findByRole('alert');
  expect(screen.queryByText('Unresolved Dispatches')).toBeNull();
  expect(screen.queryByRole('button',{name:'Begin maintenance'})).toBeNull();
});
it('cancels an in-flight change after scope withdrawal',async()=>{
  const delayed=pendingResponse();let signal:AbortSignal|null|undefined;
  const {lifetime,tree}=fixture(async(_,init)=>{
    if(init?.method!=='POST')return reply(read(idle));
    signal=init.signal;return delayed.promise;
  });
  await screen.findByRole('button',{name:'Begin maintenance'});confirm('Begin maintenance');
  await waitFor(()=>expect(signal).toBeTruthy());
  act(()=>{lifetime.abort();tree.unmount();});delayed.resolve(reply({status:'Applied',state:held,reason:null}));
  expect(signal?.aborted).toBe(true);
});
it.each([null,{...read(idle),status:'Applied'},read(null),read({...idle,enabled:1}),read({...idle,epoch:-1}),
  read({...idle,activeLeases:1.5}),read({...idle,unresolvedDispatches:null})])('rejects an invalid maintenance state %#',
  value=>expect(()=>maintenanceState(value)).toThrow());
it('accepts an applied change and an exact state that was already applied',()=>{
  expect(maintenanceReceipt({status:'Applied',state:held,reason:null},{expectedEpoch:4,enabled:true})).toEqual(held);
  expect(maintenanceReceipt({status:'AlreadyApplied',state:held,reason:null},{expectedEpoch:5,enabled:true})).toEqual(held);
});
it.each([{status:'Read'},{status:'Conflict'},{status:'AlreadyApplied'},{state:{...held,enabled:false}},{state:{...held,epoch:4}},{state:{...held,epoch:6}}])(
  'rejects a receipt for any other change %#',changes=>
    expect(()=>maintenanceReceipt({status:'Applied',state:held,reason:null,...changes},{expectedEpoch:4,enabled:true})).toThrow());
