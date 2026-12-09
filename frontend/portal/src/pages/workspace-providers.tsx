import {useRef,useState} from 'react';
import {ApiError,digest,id,record,sameId,uuid} from '../api';
import {useAction,useRead} from '../session';
import {Confirm,Feedback,Panel} from '../ui';

const invalid=()=>new ApiError(0,'Workspace provider eligibility could not be verified.');
const proof=(value:unknown):value is string=>digest(value) && value===value.toLowerCase();
function providers(raw:unknown):string[] {
  if(!Array.isArray(raw) || raw.length>64 || raw.some(s=>typeof s!=='string' || !/^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(s)) ||
    new Set(raw).size!==raw.length)throw invalid();
  return [...raw].sort();
}
export function workspaceProviderPolicy(raw:unknown,workspace:string) {
  const row=record(raw);
  if(row.version!==1 || !sameId(workspace,row.workspace) || typeof row.revision!=='number' || !Number.isSafeInteger(row.revision) ||
    row.revision<0 || !proof(row.installationRevision))throw invalid();
  if(row.revision===0 ? row.operation!==null || row.allowedProviderRefs!==null : !uuid(row.operation) || row.allowedProviderRefs===null)throw invalid();
  const allowed=row.allowedProviderRefs===null?null:providers(row.allowedProviderRefs);
  const eligible=providers(row.eligibleProviderRefs),effective=providers(row.effectiveProviderRefs);
  const expected=eligible.filter(entry=>allowed===null || allowed.includes(entry));
  if(expected.join(',')!==effective.join(','))throw invalid();
  return {workspace,revision:row.revision,installation:row.installationRevision,eligible,effective,allowed};
}
type Policy=ReturnType<typeof workspaceProviderPolicy>;
type Intent={version:1;operation:string;expectedRevision:number;expectedInstallationRevision:string;allowedProviderRefs:string[]};
export function providerReceipt(raw:unknown,workspace:string,intent:Intent) {
  const row=record(raw);
  if(row.version!==1 || !sameId(workspace,row.workspace) || !sameId(row.operation,intent.operation) ||
    row.revision!==intent.expectedRevision+1 || row.installationRevision!==intent.expectedInstallationRevision ||
    providers(row.allowedProviderRefs).join(',')!==intent.allowedProviderRefs.join(','))throw invalid();
  return {operation:intent.operation,revision:intent.expectedRevision+1};
}
function ProviderRestriction({policy,path}:{policy:Policy;path:string}) {
  const [allow,setAllow]=useState(policy.effective);
  const prior=useRef<Intent|null>(null);
  const change=useAction<ReturnType<typeof providerReceipt>>();
  const same=policy.allowed!==null && allow.join(',')===policy.allowed.join(',');
  const denied=change.error instanceof ApiError && [401,403,404].includes(change.error.status);
  if(denied)return <Feedback error={change.error}/>;
  function save() {
    const previous=prior.current;
    const intent:Intent=previous && previous.allowedProviderRefs.join(',')===allow.join(',') ? previous :
      {version:1,operation:crypto.randomUUID(),expectedRevision:policy.revision,expectedInstallationRevision:policy.installation,allowedProviderRefs:allow};
    prior.current=intent;
    void change.run(request=>request(path,v=>providerReceipt(v,policy.workspace,intent),{method:'POST',body:intent}));
  }
  return <fieldset disabled={change.busy}><legend>Workspace provider allowlist</legend>
    <p>{policy.allowed===null?'This workspace inherits the eligible installation providers.':'Saved allowlist: '+(policy.allowed.join(', ')||'No providers')+'.'}</p>
    <p>Effective providers: {policy.effective.join(', ')||'No providers'}. Policy revision {policy.revision}.</p>
    {policy.eligible.map(provider=><label key={provider}><input type="checkbox" checked={allow.includes(provider)}
      onChange={event=>setAllow(current=>event.target.checked?[...current,provider].sort():current.filter(p=>p!==provider))}/>{provider}</label>)}
    <Confirm label="Save provider restriction" disabled={same || !!change.result} action={save}>
      <p>{allow.length?'Limit this workspace to '+allow.join(', ')+'.':'Deny all provider dispatches in this workspace.'}</p>
    </Confirm>
    <Feedback error={change.error} pending={change.busy}/>
    {change.result && <p role="status">Provider restriction recorded at revision {change.result.revision}.</p>}
  </fieldset>;
}
export function WorkspaceProviders({workspace}:{workspace:string}) {
  const [opened,setOpened]=useState(false);
  const path='/api/v1/configuration/workspaces/'+id(workspace)+'/providers/eligibility';
  const view=useRead(opened?path:null,v=>workspaceProviderPolicy(v,workspace),{poll:60_000});
  return <Panel title="Delegated provider eligibility" actions={<button type="button" onClick={()=>opened?void view.refetch():setOpened(true)}>
    {opened?'Refresh provider policy':'View provider policy'}</button>}>
    {opened && <><Feedback error={view.error} pending={view.isPending}/>
      {!view.error && view.data && <ProviderRestriction key={[workspace,view.data.revision,view.data.installation].join('/')} path={path} policy={view.data}/>}</>}
  </Panel>;
}
