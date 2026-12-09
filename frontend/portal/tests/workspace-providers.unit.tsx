import {cleanup,fireEvent,render,screen,waitFor,within} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {createScope,DataScope} from '../src/session';
import {WorkspaceProviders,providerReceipt,workspaceProviderPolicy} from '../src/pages/workspace-providers';
const workspace='12000000-0000-0000-0000-000000000002',operation='12000000-0000-0000-0000-000000000003';
const revision='a'.repeat(64),url='/api/v1/configuration/workspaces/'+workspace+'/providers/eligibility';
const policy={version:1,workspace,revision:0,installationRevision:revision,operation:null,allowedProviderRefs:null,eligibleProviderRefs:['x','y'],effectiveProviderRefs:['x','y']};
const intent={version:1 as const,operation,expectedRevision:0,expectedInstallationRevision:revision,allowedProviderRefs:['x']};
const receipt={version:1,workspace,operation,installationRevision:revision,revision:1,allowedProviderRefs:['x']};
const reply=(data:unknown,status=200)=>new Response(JSON.stringify(data),{status});
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it.each([{version:0},{workspace:operation},{revision:null},{revision:.5},{revision:-1},{installationRevision:'A'.repeat(64)},{operation},{allowedProviderRefs:[]},
  {revision:1},{revision:1,operation},{effectiveProviderRefs:['y']},{eligibleProviderRefs:null},{eligibleProviderRefs:Array(65).fill('x')},
  {eligibleProviderRefs:[3]},{eligibleProviderRefs:['/private/key']},{eligibleProviderRefs:['x','x']}])('rejects malformed workspace eligibility %#',value=>{
  expect(()=>workspaceProviderPolicy({...policy,...value},workspace)).toThrow();
});
it.each([{version:2},{workspace:operation},{operation:workspace},{revision:4},{installationRevision:'b'.repeat(64)},{allowedProviderRefs:[]}])('rejects mismatched restriction receipts %#',change=>{
  expect(()=>providerReceipt({...receipt,...change},workspace,intent)).toThrow();
});
function mount(fn:(body?:typeof intent)=>Response) {
  HTMLDialogElement.prototype.showModal=function(){this.open=true;};
  HTMLDialogElement.prototype.close=function(){this.open=false;};
  vi.spyOn(globalThis,'fetch').mockImplementation(async(input,options)=>{
    expect(new URL(String(input)).pathname).toBe(url);
    return fn(options?.method==='POST'?JSON.parse(String(options.body)):undefined);
  });
  const {scope}=createScope('synthetic',workspace,()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><WorkspaceProviders workspace={workspace}/></DataScope>);
  fireEvent.click(screen.getByRole('button',{name:'View provider policy'}));
}
async function submit() {
  fireEvent.click(screen.getByRole('button',{name:'Save provider restriction'}));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button',{name:'Confirm'}));
}
it('preserves inheriting rights, explicitly confirms an empty allowlist and reconciles a lost reply with the original operation',async()=>{
  let saved:typeof intent|undefined;let first=true;const sends:(typeof intent)[]=[];
  mount(body=>{
    if(!body)return reply(saved?{...policy,operation:saved.operation,revision:1,allowedProviderRefs:[],effectiveProviderRefs:[]}:policy);
    sends.push(body);
    if(first){first=false;return reply({},503);}
    saved=body;return reply({...receipt,operation:body.operation,allowedProviderRefs:[]});
  });
  const x=await screen.findByLabelText('x');fireEvent.click(x);fireEvent.click(screen.getByLabelText('y'));
  fireEvent.click(screen.getByRole('button',{name:'Save provider restriction'}));expect(screen.getByText('Deny all provider dispatches in this workspace.')).toBeTruthy();
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button',{name:'Confirm'}));await screen.findByRole('alert');
  await submit();await screen.findByText('Saved allowlist: No providers.');
  expect(sends).toHaveLength(2);expect(sends[1]).toEqual(sends[0]);expect(sends[0]).toEqual({...intent,operation:expect.any(String),allowedProviderRefs:[]});
  expect((screen.getByRole('button',{name:'Save provider restriction'}) as HTMLButtonElement).disabled).toBe(true);
});
it('does not mutate an unreadable scope, replaces changed commands and hides prior policy on withdrawal',async()=>{
  let access=false;const sends:(typeof intent)[]=[];
  mount(body=>{if(!body)return access?reply(policy):reply({},404);sends.push(body);return reply({},sends.length===1?409:403);});
  await screen.findByRole('alert');expect(screen.queryByRole('checkbox')).toBeNull();
  access=true;fireEvent.click(screen.getByRole('button',{name:'Refresh provider policy'}));const x=await screen.findByLabelText('x');fireEvent.click(x);
  await submit();await screen.findByRole('alert');fireEvent.click(x);await submit();
  await waitFor(()=>expect(screen.queryByRole('checkbox')).toBeNull());expect(sends[0]?.operation).not.toBe(sends[1]?.operation);
});


it('accepts exact namespaced provider IDs only as checkbox text and opaque JSON values',async()=>{
  const alias='acme:reviewers/model_1.2-gpu';
  const boundary='X'+'.'.repeat(126)+'2';
  const sends:(typeof intent)[]=[];
  mount(body=>{
    if(!body)return reply({...policy,eligibleProviderRefs:[alias,boundary],effectiveProviderRefs:[alias,boundary]});
    sends.push(body);return reply({...receipt,operation:body.operation,allowedProviderRefs:body.allowedProviderRefs});
  });
  expect(await screen.findByLabelText(alias)).toBeTruthy();
  expect(screen.queryByRole('link',{name:alias})).toBeNull();
  fireEvent.click(screen.getByLabelText(boundary));await submit();
  await waitFor(()=>expect(sends).toHaveLength(1));expect(sends[0]?.allowedProviderRefs).toEqual([alias]);
});
it.each(['.leading',':leading','/leading','_leading','-leading','a\u202eprivate','ä:other','model?x','<a>','a%2fb','acme#role','A'.repeat(129)])
  ('rejects noncanonical provider identifier %#',bad=>{
    expect(()=>workspaceProviderPolicy({...policy,eligibleProviderRefs:[bad],effectiveProviderRefs:[bad]},workspace)).toThrow();
  });
