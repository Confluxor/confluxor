import {cleanup,fireEvent,render,screen,within} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {DataScope,createScope} from '../src/session';
import {nameReceipt} from '../src/pages/workspace-name';
import {readWorkspaceSettings,WorkspaceSettings} from '../src/pages/workspace-directory';

const workspace='10000000-0000-0000-0000-000000000001', other='10000000-0000-0000-0000-000000000002';
const policy='a'.repeat(64);
const base={workspace,ownership:'managed',revision:0,policyRevision:policy};
const operation='10000000-0000-0000-0000-000000000003';
const intent={operation,expectedRevision:0,expectedPolicy:policy,displayName:'Example',version:1 as const};
const json=(v:unknown,status=200)=>new Response(JSON.stringify(v),{status});
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it.each([{policyRevision:null},{policyRevision:'A'.repeat(64)},{ownership:'unknown'},{revision:-1},{revision:Number.MAX_SAFE_INTEGER},
  {displayName:'A\u200dB'},{displayName:' undecoded '},{displayName:7}])('rejects unsupported enrolled settings %#',change=>{
  expect(()=>readWorkspaceSettings({...base,...change},workspace)).toThrow();
});
it.each([{workspace:other},{operation:other},{revision:2}])('rejects wrong workspace name receipt %#',change=>{
  expect(()=>nameReceipt({workspace,operation,revision:1,...change},workspace,intent)).toThrow();
});
async function fixture(admin:boolean, responder:(method:string,body?:typeof intent)=>Response) {
  HTMLDialogElement.prototype.showModal=function(){this.open=true;};
  HTMLDialogElement.prototype.close=function(){this.open=false;};
  const sends:typeof intent[]=[];
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input,options)=>{
    const method=options?.method ?? 'GET';
    if(method==='POST'){
      expect(new URL(String(input)).pathname).toBe('/api/v1/workspaces/'+workspace+'/settings/display-name');
      const body=JSON.parse(String(options?.body));sends.push(body);return responder(method,body);
    }
    return responder(method);
  });
  const {scope}=createScope('synthetic',workspace,()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><WorkspaceSettings workspace={workspace} administrator={admin}/></DataScope>);
  fireEvent.click(screen.getByRole('button',{name:'View workspace settings'}));await screen.findByText('Ownership');
  return sends;
}
function save(){
  fireEvent.click(screen.getByRole('button',{name:'Save workspace name'}));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button',{name:'Confirm'}));
}
it.each([[false,'managed'],[true,'declarative']] as const)('requires administrator and managed ownership %s %s',async(admin,ownership)=>{
  await fixture(admin,()=>json({...base,ownership,displayName:'Declared workspace'}));await screen.findByText('Declared workspace');
  expect(screen.queryByRole('button',{name:'Save workspace name'})).toBeNull();
});
it('retries the exact display name operation and reloads the authoritative settings',async()=>{
  let attempt=0;
  const sends=await fixture(true,(method,body)=>{
    if(method==='GET')return json(attempt<2?base:{...base,displayName:'New café',revision:1});
    return ++attempt===1 ? json({},503):json({operation:body!.operation,workspace,revision:1},201);
  });
  const name=screen.getByLabelText('New workspace display name');
  fireEvent.change(name,{target:{value:'\u200d'}});await screen.findByRole('alert');
  expect(screen.getByRole('button',{name:'Save workspace name'})).toHaveProperty('disabled',true);
  fireEvent.change(name,{target:{value:' New cafe\u0301 '}});save();await screen.findByRole('alert');save();
  await screen.findByText('New café',{selector:'dd'});expect(sends).toHaveLength(2);expect(sends[0]).toEqual(sends[1]);
  expect(sends[0]).toMatchObject({expectedPolicy:policy,expectedRevision:0,displayName:'New café',version:1});
  expect(screen.getByRole('button',{name:'Save workspace name'})).toHaveProperty('disabled',true);
});
it('removes the name control and old settings when a fresh read conceals the workspace',async()=>{
  let visible=true;await fixture(true,()=>visible?json({...base,displayName:'Team name'}):json({},404));
  await screen.findByLabelText('New workspace display name');visible=false;
  fireEvent.click(screen.getByRole('button',{name:'Refresh workspace settings'}));await screen.findByRole('alert');
  expect(screen.queryByLabelText('New workspace display name')).toBeNull();
});
it('requires a new confirmation against the revision returned after another client changes the name',async()=>{
  let updated=false;
  const sends=await fixture(true,(method,body)=>{
    if(method==='GET')return json(updated?{...base,revision:1,displayName:'From CLI'}:base);
    if(!updated){updated=true;return json({},409);}
    return json({operation:body!.operation,workspace,revision:2},201);
  });
  fireEvent.change(screen.getByLabelText('New workspace display name'),{target:{value:'First proposal'}});
  save();await screen.findByRole('alert');expect(sends).toHaveLength(1);
  fireEvent.click(screen.getByRole('button',{name:'Refresh workspace settings'}));
  await screen.findByText('From CLI',{selector:'dd'});
  expect(screen.getByLabelText('New workspace display name')).toHaveProperty('value','From CLI');
  fireEvent.change(screen.getByLabelText('New workspace display name'),{target:{value:'Reviewed proposal'}});
  save();await screen.findByText('Workspace name recorded at revision 2.');
  expect(sends[1]?.expectedRevision).toBe(1);expect(sends[0]?.operation).not.toBe(sends[1]?.operation);
});
