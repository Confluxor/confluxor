import {useState} from 'react';
import { utcTimestamp,ApiError,digest,record,rows,sameId,uuid} from '../api';
import {useAction,useRead} from '../session';
import {Facts,Feedback,Panel} from '../ui';

export { credentialRead } from './installation-grants';
export { credentialValidate } from './installation-grants';
const route='/api/v1/platform/credential-references';
const invalid=()=>new ApiError(0,'Credential selection metadata could not be verified.');
const hash=(value:unknown):value is string=>digest(value) && value===value.toLowerCase();
export function credentialSelection(raw:unknown){
  const r=record(raw);
  if(!hash(r.ref) || !hash(r.recipient) || !hash(r.receipt) || !uuid(r.version) ||
    typeof r.provider!=='string' || !/^[a-zA-Z0-9][a-zA-Z0-9._-]{0,79}$/.test(r.provider) ||
    r.owner!=='deployment' || r.state!=='enrolled' || r.upstreamValidity!=='unknown' ||
    r.expiresAtUtc!==null || r.qualifiedAtUtc!==null || !utcTimestamp(r.routeQualifiedAtUtc) || !utcTimestamp(r.routeExpiresAtUtc) ||
    Date.parse(r.routeExpiresAtUtc)<=Date.parse(r.routeQualifiedAtUtc))throw invalid();
  const instrument=r.mechanism==='instrument-issuer-bearer';
  const purposes=instrument?['authorize-native-inference','settle-native-inference']:['gateway-inference'];
  const supplied=r.purposes;
  if((!instrument && r.mechanism!=='gateway-bearer') || !Array.isArray(supplied) ||
    supplied.length!==purposes.length || !purposes.every(p=>supplied.includes(p)))throw invalid();
  return {ref:r.ref,provider:r.provider,mechanism:r.mechanism as string,purposes,recipient:r.recipient,version:r.version,
    receipt:r.receipt,routeQualifiedAtUtc:r.routeQualifiedAtUtc,routeExpiresAtUtc:r.routeExpiresAtUtc};
}
type Selection=ReturnType<typeof credentialSelection>;
export function referenceList(raw:unknown){
  const items=rows(record(raw).references).map(credentialSelection);
  if(items.length>16 || new Set(items.map(i=>i.ref)).size!==items.length || new Set(items.map(i=>i.provider)).size!==items.length)throw invalid();
  return items;
}
export function validationReceipt(raw:unknown,operation:string,selected:Selection,check:'selection'|'custody'='selection'){
  const r=record(raw);
  if(!sameId(r.operation,operation) || r.ref!==selected.ref || !sameId(r.version,selected.version) || r.receipt!==selected.receipt ||
    (check==='custody' ? r.state!=='custody-verified' || r.upstreamValidity!=='unknown' : r.state!=='selection-validated'))throw invalid();
  return true;
}
function CredentialDetail({selected,validate,verifyCustody}:{selected:Selection;validate:boolean;verifyCustody?:boolean}){
  const view=useRead(route+'/'+selected.ref,raw=>{
    const detail=credentialSelection(raw);
    if(detail.ref!==selected.ref || detail.version!==selected.version || detail.receipt!==selected.receipt || detail.provider!==selected.provider)
      throw invalid();
    return detail;
  });
  const action=useAction<'selection'|'custody'>(false);
  const current=view.error?undefined:view.data;
  function check(s:Selection,type:'selection'|'custody'){
    const operation=crypto.randomUUID();
    const custody=type==='custody';
    void action.run(async request=>{
      await request(route+'/'+s.ref+(custody?'/custody-verification':'/operations'),v=>validationReceipt(v,operation,s,type),
        {method:'POST',body:{operation,action:custody?'validate-custody':'validate-selection',expectedVersion:s.version,expectedReceipt:s.receipt}});
      return type;
    });
  }
  return <section aria-label={'Selected credential reference for '+selected.provider}>
    <Feedback error={view.error} pending={view.isPending}/>
    {current && <>
      <Facts data={{reference:current.ref,version:current.version,mechanism:current.mechanism,recipient:current.recipient,
        purposes:current.purposes.join(', '),receipt:current.receipt,routeQualifiedAtUtc:current.routeQualifiedAtUtc,routeExpiresAtUtc:current.routeExpiresAtUtc}}/>
      <p>Deployment-owned enrollment. Upstream credential validity, qualification and expiry are unknown.</p>
      {validate && <button type="button" disabled={action.busy} onClick={()=>check(current,'selection')}>Validate selected credential metadata</button>}
      {verifyCustody && <button type="button" disabled={action.busy} onClick={()=>check(current,'custody')}>Verify local credential custody</button>}
      <Feedback error={action.error} pending={action.busy}/>
      {validate && action.result==='selection' && <p role="status">Selected public version and receipt verified.</p>}
      {verifyCustody && action.result==='custody' && <p role="status">Local custody verified for this version.</p>}
    </>}
  </section>;
}
export function CredentialReferences({validate,verifyCustody}:{validate:boolean;verifyCustody?:boolean}){
  const [selected,select]=useState('');
  const list=useRead(route,referenceList,{poll:60_000});
  const active=list.data?.find(item=>item.ref===selected);
  return <Panel title="Provider credential references" actions={<button type="button" onClick={()=>{select('');void list.refetch();}}>Refresh credential references</button>}>
    <Feedback error={list.error} pending={list.isPending}/>
    {!list.error && list.data && <>
      {list.data.length?<label>Enrolled provider<select value={active?.ref??''} onChange={e=>select(e.target.value)}>
        <option value="">Select a provider</option>{list.data.map(item=><option key={item.ref} value={item.ref}>{item.provider}</option>)}</select></label>:
        <p>No public provider credential references are enrolled.</p>}
      {active && <CredentialDetail key={active.ref+active.receipt+active.version} selected={active} validate={validate} verifyCustody={verifyCustody}/>}
    </>}
  </Panel>;
}
