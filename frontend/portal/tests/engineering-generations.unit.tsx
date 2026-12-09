import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { EngineeringGenerations, engineeringChanges, engineeringRead, engineeringReceipt, engineeringState } from '../src/pages/engineering-generations';
import { installationGrants } from '../src/pages/installation';

const ids=['00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002','00000000-0000-0000-0000-000000000003','00000000-0000-0000-0000-000000000004'] as const;
const [defaultId,other,actor,operation]=ids;
const revision='a'.repeat(64), inventory='b'.repeat(64);
const provider={id:'fixture-provider',model:null,enabled:true,funding:'Local',location:'InsideDeployment'};
const generation={generation:defaultId,revision,profile:'Local',routing:'OperatorSelected',execution:'Local',roles:['author'],providers:[provider]};
const initial={owner:'managed',version:0,inventory,defaultGeneration:defaultId,runningGeneration:defaultId,loadedVersion:0,latest:null,selected:null,rollbackVersions:[],generations:[generation,{...generation,generation:other}]};
const external={...initial,owner:'deployment',inventory:null,defaultGeneration:null,runningGeneration:null,generations:[]};
const staged={action:'stage',actor,operation,version:1,inventory,revision,generation:other,sourceVersion:0};
const activated={...staged,action:'activate',version:2,sourceVersion:1};
const selected={...initial,version:2,latest:activated,selected:activated,rollbackVersions:[0]};
const json=(data:unknown,status=200)=>new Response(JSON.stringify(data),{status});
afterEach(()=>{cleanup();vi.restoreAllMocks();});
function fixture(fetch:typeof globalThis.fetch,grants=engineeringChanges) {
  vi.spyOn(globalThis,'fetch').mockImplementation(fetch);
  const boundary=createScope('fake','',vi.fn(),new AbortController().signal);
  render(<DataScope scope={boundary.scope}><EngineeringGenerations grants={new Set(grants)} actor={actor}/></DataScope>);
}
function confirm(name:string){
  HTMLDialogElement.prototype.showModal=function(){this.open=true;};
  HTMLDialogElement.prototype.close=function(){this.open=false;};
  const b=screen.getByRole('button',{name});fireEvent.click(b);fireEvent.click(within(b.nextElementSibling as HTMLElement).getByText('Confirm'));
}
it('stages an approved catalog, activates it, and rolls back with exact versioned identities',async()=>{
  let snapshot:unknown=initial;
  const writes:string[]=[];
  fixture(async(input,init)=>{
    const action=String(input).split('/').pop();
    if(action==='generations')return json(snapshot);
    const req=JSON.parse(String(init?.body));
    expect(req.expectedInventory).toBe(inventory);writes.push(action!);
    if(action==='stage'){
      expect(req).toMatchObject({version:1,generation:other,sourceVersion:0,expectedVersion:0});
      const ev={...staged,operation:req.operation};snapshot={...initial,version:1,latest:ev};return json(ev,201);
    }
    if(action==='activate'){
      expect(req).toMatchObject({sourceVersion:1,expectedVersion:1,generation:null});
      const ev={...activated,operation:req.operation};snapshot={...selected,latest:ev,selected:ev};return json(ev,201);
    }
    expect(req).toMatchObject({sourceVersion:0,expectedVersion:2,generation:null});
    const ev={...activated,action:'rollback',sourceVersion:0,version:3,generation:defaultId,operation:req.operation};
    snapshot={...selected,version:3,latest:ev,selected:ev};return json(ev,200);
  });
  fireEvent.change(await screen.findByLabelText('Approved engineering generation'),{target:{value:other}});
  await screen.findByRole('table',{name:'Generation providers'});confirm('Stage engineering generation');
  await screen.findByRole('button',{name:'Activate engineering generation'});confirm('Activate engineering generation');
  await screen.findByText('Selected engineering generation awaits Worker restart.');
  fireEvent.change(await screen.findByLabelText('Engineering rollback version'),{target:{value:'0'}});
  confirm('Roll back engineering generation');await waitFor(()=>expect(writes).toEqual(['stage','activate','rollback']));
  await screen.findByText('rollback');snapshot={...selected,loadedVersion:2,runningGeneration:other};fireEvent.click(screen.getByText('Refresh engineering generations'));
  await screen.findByText('Selected engineering generation is loaded.');
});
it('retries uncertain stages under the same operation and hides malformed success',async()=>{
  const ids:string[]=[];
  fixture(async(input,init)=>{
    if(String(input).endsWith('/generations'))return json(initial);
    ids.push(JSON.parse(String(init?.body)).operation);
    return ids.length===1?json({},503):json({...staged,actor:defaultId});
  });
  fireEvent.change(await screen.findByLabelText('Approved engineering generation'),{target:{value:other}});
  confirm('Stage engineering generation');await screen.findByRole('alert');confirm('Stage engineering generation');
  await waitFor(()=>expect(ids.length).toBe(2));expect(ids[0]).toBe(ids[1]);
  expect(screen.queryByText('Selected engineering generation is loaded.')).toBeNull();
});
it('presents an externally controlled deployment with no mutation controls',async()=>{
  fixture(async()=>json(external));
  await screen.findByText('The deployment owns engineering configuration.');expect(screen.queryByRole('button')).toBeNull();
});
it.each([401,403,404])('conceals the panel when the Worker withdraws the engineering read with %i',async status=>{
  fixture(async()=>json({},status));await waitFor(()=>expect(screen.queryByText('Engineering generations')).toBeNull());
});
it('provides inspection when the present installation grant is read only',async()=>{
  fixture(async()=>json(selected),[]);
  fireEvent.change(await screen.findByLabelText('Approved engineering generation'),{target:{value:defaultId}});
  await screen.findByText('fixture-provider');
  for(const action of ['Stage engineering generation','Activate engineering generation','Roll back engineering generation'])
    expect(screen.queryByRole('button',{name:action})).toBeNull();
  const scope=(ops:string[])=>installationGrants({principal:actor,identityKind:'user',authorizationVersion:1,workspace:null,
    installationGrants:ops.map(operation=>({operation,scope:'installation',revision}))},actor);
  expect(scope(engineeringChanges).size).toBe(0);expect(scope([engineeringRead,...engineeringChanges]).size).toBe(4);
});
it.each([{owner:'other'},{version:2},{loadedVersion:-1},{loadedVersion:1},{inventory:'bad'},{defaultGeneration:actor},{runningGeneration:null},
  {rollbackVersions:[0]},{...selected,rollbackVersions:[0,0]},{...selected,selected:staged},{...selected,version:1,latest:staged},
  {generations:[generation,generation]},{generations:[{...generation,generation:'bad'}]},{generations:[{...generation,roles:[{}]}]},
  {generations:[{...generation,profile:''}]},{generations:[{...generation,providers:[provider,provider]}]},
  {generations:[{...generation,providers:[{...provider,model:''}]}]},{generations:[{...generation,providers:[{...provider,enabled:0}]}]},
  {latest:{...staged,operation:'bad'}},{latest:{...staged,actor:'bad'}},{latest:{...staged,action:'activate'}},{latest:{...staged,sourceVersion:1}},
  {latest:{...staged,inventory:'bad'}},{latest:{...staged,revision:'x'}},{latest:{...staged,generation:''}},
  {latest:{...staged,version:0}},{owner:'deployment',defaultGeneration:null,runningGeneration:null,inventory:null}])('rejects inconsistent generation evidence %#',
  patch=>expect(()=>engineeringState({...initial,...patch})).toThrow());
it.each([{operation:actor},{actor:other},{revision:inventory},{inventory:revision},{sourceVersion:1,action:'rollback'},{generation:actor},{generation:defaultId},{version:2}])('refuses a receipt for another catalog, actor or operation %#',patch=>{
  const state=engineeringState(initial);if(state.owner!=='managed')throw Error();
  expect(()=>engineeringReceipt({...staged,...patch},'stage',{version:1,operation,expectedVersion:0,expectedInventory:inventory,sourceVersion:0,generation:other},actor,state)).toThrow();
});
