import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { financePage, InstallationFinance } from '../src/pages/installation-finance';
import { fundingReceipt, validCeiling } from '../src/pages/funding-ceiling';
import { installationGrants } from '../src/pages/installation';
const id='00000000-0000-0000-0000-000000000001', op='00000000-0000-0000-0000-000000000002';
const account={id,resource:'MonetarySpend',currency:'USD',quotaWindow:null,ceiling:'100',declaredCeiling:'100',consumed:'10.123456',reserved:'0.123456',startsAt:null,endsAt:null,version:0,managed:true};
const page={accounts:[account],nextAfter:null,observedAtUtc:'2026-12-09T00:00:00Z'};
const intent={version:1 as const,operation:op,account:id,expectedVersion:0,ceiling:'80'};
const accepted={operation:op,account:id,version:1,ceiling:'80.0'};
afterEach(()=>{cleanup();vi.restoreAllMocks();});
function fixture(fetch:typeof globalThis.fetch,manage=true){
  vi.spyOn(globalThis,'fetch').mockImplementation(fetch);
  const b=createScope('synthetic','',vi.fn(),new AbortController().signal);
  render(<DataScope scope={b.scope}><InstallationFinance canManage={manage}/></DataScope>);
}
const reply=(raw:unknown,status=200)=>new Response(JSON.stringify(raw),{status});
function confirm(){
  HTMLDialogElement.prototype.showModal=function(){this.open=true;};HTMLDialogElement.prototype.close=function(){this.open=false;};
  const b=screen.getByRole('button',{name:'Change financial ceiling'});fireEvent.click(b);
  fireEvent.click(within(b.nextElementSibling as HTMLDialogElement).getByText('Confirm'));
}
it('submits an exact confirmed USD ceiling and refreshes the same durable account',async()=>{
  let state=page;const writes:unknown[]=[];
  fixture(async(input,init)=>{
    if(!String(input).endsWith('/ceiling'))return reply(state);
    const req=JSON.parse(String(init?.body));writes.push(req);
    state={...page,accounts:[{...account,version:1,ceiling:req.ceiling}]};return reply({...accepted,operation:req.operation,ceiling:req.ceiling},201);
  });
  const field=await screen.findByLabelText('New USD ceiling');
  fireEvent.change(field,{target:{value:'10.246911'}});await screen.findByRole('alert');
  expect((screen.getByRole('button',{name:'Change financial ceiling'}) as HTMLButtonElement).disabled).toBe(true);
  fireEvent.change(field,{target:{value:'10.246912'}});confirm();
  await waitFor(()=>expect(writes).toEqual([{version:1,account:id,operation:expect.any(String),expectedVersion:0,ceiling:'10.246912'}]));
  await screen.findByRole('cell',{name:'10.246912'});expect(screen.getByRole('cell',{name:'100'})).toBeTruthy();
});
it('replays the exact financial operation after unavailable status and ignores a stale reject',async()=>{
  const ops:string[]=[];
  fixture(async(input,init)=>{
    if(!String(input).endsWith('/ceiling'))return reply(page);
    ops.push(JSON.parse(String(init?.body)).operation);return reply({},ops.length===1?503:409);
  });
  fireEvent.change(await screen.findByLabelText('New USD ceiling'),{target:{value:'90'}});confirm();await screen.findByRole('alert');
  confirm();await waitFor(()=>expect(ops.length).toBe(2));expect(ops[0]).toBe(ops[1]);
  expect(screen.queryByRole('cell',{name:'90'})).toBeNull();
});
it.each([false,true])('conceals adjustment when the account or grant is deployment-owned %#',async canManage=>{
  fixture(async()=>reply({...page,accounts:[{...account,managed:!canManage}]}),canManage);
  await screen.findByRole('table',{name:'Global capacity accounts'});expect(screen.queryByLabelText('New USD ceiling')).toBeNull();
});
it('keeps lifecycle authorization scoped to a current matching financial read grant',()=>{
  const grant=(operation:string)=>({operation,scope:'installation',revision:'b'.repeat(64)});
  const receipt={principal:id,identityKind:'user',authorizationVersion:1,workspace:null,installationGrants:[grant('installation.finance.manage')]};
  expect(installationGrants(receipt,id).size).toBe(0);
  expect(installationGrants({...receipt,installationGrants:[...receipt.installationGrants,grant('installation.finance.read')]},id).size).toBe(2);
});
it.each(['1e2','+10','1,000','01','0.1234567','101','-1','10','1'+'0'.repeat(25),'1000000000000000000000000.1',
  '999999999999999999999999.123456'])('refuses a malformed, excessive, underfunded or inexact ceiling %#',amount=>{
  expect(validCeiling(amount,account)).toBe(false);
});
it('preserves amounts beyond JavaScript safe integer precision and less than one micro-unit margins',()=>{
  const huge={...account,declaredCeiling:'1000000000000000000000000',consumed:'987654321098765432.123455999999',reserved:'0.000000000001'};
  expect(validCeiling('987654321098765432.123456',huge)).toBe(true);
  expect(validCeiling('987654321098765432.123455',huge)).toBe(false);
  expect(validCeiling(huge.declaredCeiling,huge)).toBe(true);
});
it.each([{managed:3},{version:-1},{declaredCeiling:null},{currency:'EUR'},{resource:'UsageCredits',currency:null}])('fails closed on malformed or inconsistent finance control projection %#',patch=>{
  expect(()=>financePage({...page,accounts:[{...account,...patch}]})).toThrow();
});
it.each([{operation:id},{account:op},{version:2},{ceiling:'80.000001'},{ceiling:80},{ceiling:'NaN'}])('rejects an unrelated or imprecise financial mutation receipt %#',patch=>{
  expect(()=>fundingReceipt({...accepted,...patch},intent)).toThrow();
});
