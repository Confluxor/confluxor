import { useRef, useState } from 'react';
import { ApiError, record, sameId } from '../api';
import { useAction } from '../session';
import { Confirm, Feedback } from '../ui';

export type ManagedAccount={id:string;resource:string;currency:string|null;ceiling:string;consumed:string;reserved:string;declaredCeiling:string;version:number;managed:boolean};
type Intent={version:1;operation:string;account:string;expectedVersion:number;ceiling:string};
const units=(s:string)=>{const [whole,fraction='']=s.split('.');return BigInt(whole!+fraction.padEnd(28,'0'));};
export function validCeiling(raw:string,account:ManagedAccount){
  if(!/^(0|[1-9]\d{0,24})(?:\.\d{1,6})?$/.test(raw) || raw.length>31) return false;
  const [whole, fraction='']=raw.split('.');
  if (BigInt(whole!+fraction.replace(/0+$/,''))>79228162514264337593543950335n) return false;
  const n=units(raw);
  return n<=units('1000000000000000000000000') && n<=units(account.declaredCeiling) && n>=units(account.consumed)+units(account.reserved);
}
export function fundingReceipt(raw:unknown,intent:Intent){
  const r=record(raw);
  if(!sameId(r.operation,intent.operation) || !sameId(r.account,intent.account) || r.version!==intent.expectedVersion+1 ||
      typeof r.ceiling!=='string' || !/^\d{1,25}(?:\.\d{1,6})?$/.test(r.ceiling) || units(r.ceiling)!==units(intent.ceiling)) throw new ApiError(0,'The financial ceiling receipt could not be verified.');
  return {version:r.version,ceiling:r.ceiling};
}
export function FundingCeiling({account}:{account:ManagedAccount}) {
  const [amount,setAmount]=useState('');
  const prior=useRef<Intent|null>(null);
  const action=useAction<ReturnType<typeof fundingReceipt>>();
  const valid=validCeiling(amount,account);
  function apply(){
    if(!valid)return;
    const intent=prior.current?.ceiling===amount?prior.current:{version:1 as const,account:account.id,expectedVersion:account.version,operation:crypto.randomUUID(),ceiling:amount};
    prior.current=intent;
    void action.run(request=>request('/api/v1/platform/finance/ceiling',v=>fundingReceipt(v,intent),{method:'POST',body:intent}));
  }
  return <fieldset disabled={action.busy}><legend>Adjust USD ceiling for {account.id}</legend>
    <p>Declared ceiling {account.declaredCeiling} USD. Consumed {account.consumed} USD. Reserved {account.reserved} USD.</p>
    <label>New USD ceiling<input type="text" inputMode="decimal" maxLength={31} value={amount} onChange={e=>setAmount(e.target.value)}/></label>
    {amount && !valid && <p role="alert">Enter a USD amount within the declared ceiling and at least the consumed and reserved total, using up to six decimal places.</p>}
    <Confirm label="Change financial ceiling" disabled={!valid} action={apply}>
      <p>Change the {account.resource} ceiling for account {account.id} from {account.ceiling} USD to {amount} USD at expected version {account.version}.</p>
    </Confirm>
    <Feedback pending={action.busy} error={action.error}/>
  </fieldset>;
}
