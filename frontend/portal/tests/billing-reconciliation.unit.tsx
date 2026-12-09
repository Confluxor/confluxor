import {cleanup,fireEvent,render,screen,within} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {createScope,DataScope} from '../src/session';
import {BillingAuthority,billingGrant,settleTerminalReceipt,terminalReceipt} from '../src/pages/billing-reconciliation';
import {installationGrants} from '../src/pages/installation';
import {Recovery} from '../src/pages/workspace-operations';
const workspace='10000000-0000-0000-0000-000000000011',job='10000000-0000-0000-0000-000000000012';
const dispatch='10000000-0000-0000-0000-000000000013';
const row={job,dispatch,version:4,reason:'UncertainDispatch'};
const exact=terminalReceipt(workspace,row)!;
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it('requires an actual workspace case with a concrete receipt and positive exact version',()=>{
  for(const args of [{job:0},{dispatch:'user-input'},{version:0},{version:4.4}])expect(terminalReceipt(workspace,{...row,...args})).toBeNull();
  expect(terminalReceipt('unknown',row)).toBeNull();
  expect(exact).toEqual({version:1,operation:dispatch,workspace,job,receipt:dispatch,expectedVersion:4,reason:'terminal-receipt'});
});
it('requires independent current financial read and reconciliation at the same revision',()=>{
  const grants=(ops:string[],mixed=false)=>installationGrants({principal:job,identityKind:'user',authorizationVersion:1,workspace:null,
    installationGrants:ops.map((operation,i)=>({operation,scope:'installation',revision:(mixed && i?'b':'a').repeat(64)}))},job);
  expect(grants([billingGrant]).size).toBe(0);
  expect(grants(['installation.finance.read',billingGrant],true).has(billingGrant)).toBe(false);
  expect(grants(['installation.finance.read',billingGrant]).has(billingGrant)).toBe(true);
});
it.each([{status:'queued',state:'Completed'},{status:'AlreadyApplied',state:9},{status:'Applied',state:'billed'}])('refuses incomplete server outcomes %#',async raw=>{
  vi.spyOn(globalThis,'fetch').mockResolvedValue(new Response(JSON.stringify(raw)));
  const {scope}=createScope('fixture','',()=>{},new AbortController().signal);scope.verify=async()=>{};
  await expect(settleTerminalReceipt(scope,exact,new AbortController().signal)).rejects.toThrow();
});
it('denies an absent revalidator and a withdrawal between verification and submission',async()=>{
  const fetch=vi.spyOn(globalThis,'fetch');const workspaceLife=new AbortController();
  const {scope}=createScope('fixture','',()=>{},new AbortController().signal);
  await expect(settleTerminalReceipt(scope,exact,workspaceLife.signal)).rejects.toThrow();
  scope.verify=async()=>{workspaceLife.abort();};
  await expect(settleTerminalReceipt(scope,exact,workspaceLife.signal)).rejects.toThrow();expect(fetch).not.toHaveBeenCalled();
});
it.each(['Applied','AlreadyApplied'])('binds a selected workspace case and retains an uncertain result after %s',async status=>{
  const requests:unknown[]=[];
  vi.spyOn(globalThis,'fetch').mockImplementation(async(url,init)=>{
    if(init?.method==='POST'){
      expect(new URL(String(url)).pathname).toBe('/api/v1/platform/billing/reconciliation');
      requests.push(JSON.parse(String(init.body)));return new Response(JSON.stringify({status,state:'ReconciliationRequired'}));
    }
    return new Response(JSON.stringify([row]));
  });
  const installation=createScope('fixture','',()=>{},new AbortController().signal);
  const tenant=createScope('fixture',workspace,()=>{},new AbortController().signal);
  const checks:string[]=[];installation.scope.verify=async()=>{checks.push('installation');};tenant.scope.verify=async()=>{checks.push('workspace');};
  const {rerender}=render(<DataScope scope={tenant.scope}><BillingAuthority.Provider value={installation.scope}><Recovery/></BillingAuthority.Provider></DataScope>);
  if(!HTMLDialogElement.prototype.showModal)HTMLDialogElement.prototype.showModal=function(){this.open=true;};
  if(!HTMLDialogElement.prototype.close)HTMLDialogElement.prototype.close=function(){this.open=false;};
  fireEvent.click(await screen.findByRole('button',{name:'Inspect receipt'}));
  expect(requests).toEqual([]);
  fireEvent.click(screen.getByRole('button',{name:'Reconcile recorded billing receipt'}));
  fireEvent.click(within(screen.getByRole('dialog',{name:'Reconcile recorded billing receipt'})).getByRole('button',{name:'Confirm'}));
  await screen.findByText(/uncertain exposure remains held/);expect(checks).toEqual(['workspace','installation']);expect(requests).toEqual([exact]);
  rerender(<DataScope scope={tenant.scope}><BillingAuthority.Provider value={null}><Recovery/></BillingAuthority.Provider></DataScope>);
  expect(screen.queryByText(/uncertain exposure remains held/)).toBeNull();
});
