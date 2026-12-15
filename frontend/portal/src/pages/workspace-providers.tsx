import {useRef,useState} from 'react';
import {accessDenied,ApiError,digest,id,record,sameId,uuid} from '../api';
import {useAction,useRead} from '../session';
import {Confirm,Facts,Feedback,Panel} from '../ui';
import {inputLimitList,inputLimitSource,inputLimitValue,subscriptionInputLimit,type SubscriptionInputLimit,type SubscriptionInputSource} from './provider-configuration';

const invalid=()=>new ApiError(0,'Workspace provider eligibility could not be verified.');
const proof=(value:unknown):value is string=>digest(value) && value===value.toLowerCase();
function providers(raw:unknown):string[] {
  if(!Array.isArray(raw) || raw.length>64 || raw.some(s=>typeof s!=='string' || !/^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(s)) ||
    new Set(raw).size!==raw.length)throw invalid();
  return [...raw].sort();
}
function overrides(raw:unknown) {
  return inputLimitList(raw,entry=>subscriptionInputLimit(entry,invalid),invalid)
    .sort((left,right)=>left.provider < right.provider ? -1 : Number(left.provider !== right.provider));
}
type EffectiveLimit=SubscriptionInputLimit & {source:SubscriptionInputSource;ceilingWords:number;ceilingSerializedBytes:number};
function subscriptionLimits(raw:unknown) {
  return inputLimitList(raw,(entry):EffectiveLimit=>{
    const limit=subscriptionInputLimit(entry,invalid);
    const {source,ceilingWords,ceilingSerializedBytes}=entry;
    if ((source!=='default' && source!=='route' && source!=='workspace') ||
        !inputLimitValue(ceilingWords) || !inputLimitValue(ceilingSerializedBytes) ||
        limit.maximumWords>ceilingWords || limit.maximumSerializedBytes>ceilingSerializedBytes) throw invalid();
    return {...limit,source,ceilingWords,ceilingSerializedBytes};
  },invalid);
}

export function workspaceProviderPolicy(raw:unknown,workspace:string) {
  const row=record(raw);
  if(row.version!==1 || !sameId(workspace,row.workspace) || typeof row.revision!=='number' || !Number.isSafeInteger(row.revision) ||
    row.revision<0 || !proof(row.installationRevision))throw invalid();
  if(row.revision===0 ? row.operation!==null || row.allowedProviderRefs!==null :
    !uuid(row.operation) || row.allowedProviderRefs===null && row.subscriptionInputLimitOverrides===undefined)throw invalid();
  const allowed=row.allowedProviderRefs===null?null:providers(row.allowedProviderRefs);
  const eligible=providers(row.eligibleProviderRefs),effective=providers(row.effectiveProviderRefs);
  const expected=eligible.filter(entry=>allowed===null || allowed.includes(entry));
  if(expected.join(',')!==effective.join(','))throw invalid();
  const limits=row.subscriptionInputLimits===undefined?undefined:subscriptionLimits(row.subscriptionInputLimits);
  const saved=row.subscriptionInputLimitOverrides===undefined?undefined:overrides(row.subscriptionInputLimitOverrides);
  return {workspace,revision:row.revision,installation:row.installationRevision,eligible,effective,allowed,limits,saved};
}
type Policy=ReturnType<typeof workspaceProviderPolicy>;
type Intent={version:1;operation:string;expectedRevision:number;expectedInstallationRevision:string;allowedProviderRefs:string[];
  subscriptionInputLimitOverrides?:SubscriptionInputLimit[];preserveProviderEligibility?:true};
export function providerReceipt(raw:unknown,workspace:string,intent:Intent,savedAllowlist?:string[]|null) {
  const row=record(raw);
  const expectedAllowlist=intent.preserveProviderEligibility?savedAllowlist:intent.allowedProviderRefs;
  const actualAllowlist=row.allowedProviderRefs===null?null:providers(row.allowedProviderRefs);
  if(row.version!==1 || !sameId(workspace,row.workspace) || !sameId(row.operation,intent.operation) ||
    row.revision!==intent.expectedRevision+1 || row.installationRevision!==intent.expectedInstallationRevision ||
    JSON.stringify(actualAllowlist)!==JSON.stringify(expectedAllowlist) ||
    intent.subscriptionInputLimitOverrides!==undefined &&
      JSON.stringify(overrides(row.subscriptionInputLimitOverrides))!==JSON.stringify(intent.subscriptionInputLimitOverrides))throw invalid();
  return {operation:intent.operation,revision:intent.expectedRevision+1};
}
type Draft = { provider: string; words: string; bytes: string };

function ProviderRestriction({policy,path}:{policy:Policy;path:string}) {
  const [allow,setAllow]=useState(policy.effective);
  const [drafts,setDrafts]=useState<Draft[]>(()=> (policy.saved ?? []).map(limit=>({
    provider:limit.provider,words:String(limit.maximumWords),bytes:String(limit.maximumSerializedBytes)
  })));
  const prior=useRef<Intent|null>(null);
  const change=useAction<ReturnType<typeof providerReceipt>>();
  const nextLimits=overrides(drafts.filter(draft=>inputLimitValue(Number(draft.words)) && inputLimitValue(Number(draft.bytes)))
    .map(draft=>({provider:draft.provider,maximumWords:Number(draft.words),maximumSerializedBytes:Number(draft.bytes)})));
  const limitsChanged=JSON.stringify(drafts.map(draft=>[draft.provider,draft.words,draft.bytes]).sort())!==
    JSON.stringify((policy.saved ?? []).map(limit=>[limit.provider,String(limit.maximumWords),String(limit.maximumSerializedBytes)]).sort());
  const valid=nextLimits.length===drafts.length && nextLimits.every(limit=>{
    const ceiling=policy.limits?.find(entry=>entry.provider===limit.provider);
    return !ceiling || limit.maximumWords<=ceiling.ceilingWords && limit.maximumSerializedBytes<=ceiling.ceilingSerializedBytes;
  });
  const same=policy.allowed!==null && allow.join(',')===policy.allowed.join(',');
  const preserveEligibility=limitsChanged && allow.join(',')===policy.effective.join(',');
  const denied=accessDenied(change.error);
  if(denied)return <Feedback error={change.error}/>;
  function save() {
    if (limitsChanged && !valid) return;
    const values = {allowedProviderRefs:allow,...(limitsChanged?{subscriptionInputLimitOverrides:nextLimits}:{}),
      ...(preserveEligibility?{preserveProviderEligibility:true as const}:{})};
    const previous=prior.current;
    const intent:Intent=previous && previous.allowedProviderRefs.join(',')===allow.join(',') &&
      previous.preserveProviderEligibility===values.preserveProviderEligibility &&
      JSON.stringify(previous.subscriptionInputLimitOverrides)===JSON.stringify(values.subscriptionInputLimitOverrides) ? previous :
      {version:1,operation:crypto.randomUUID(),expectedRevision:policy.revision,expectedInstallationRevision:policy.installation,...values};
    prior.current=intent;
    void change.run(request=>request(path,v=>providerReceipt(v,policy.workspace,intent,policy.allowed),{method:'POST',body:intent}));
  }
  function edit(provider:string, draft?:Draft) {
    setDrafts(current=>[...current.filter(item=>item.provider!==provider),...(draft?[draft]:[])]);
  }
  return <fieldset disabled={change.busy}><legend>Workspace provider allowlist</legend>
    <p>{policy.allowed===null?'This workspace inherits the eligible installation providers.':'Saved allowlist: '+(policy.allowed.join(', ')||'No providers')+'.'}</p>
    <p>Effective providers: {policy.effective.join(', ')||'No providers'}. Policy revision {policy.revision}.</p>
    {policy.eligible.map(provider=><label key={provider}><input type="checkbox" checked={allow.includes(provider)}
      onChange={event=>setAllow(current=>event.target.checked?[...current,provider].sort():current.filter(p=>p!==provider))}/>{provider}</label>)}
    {!!policy.limits?.length && <h3>Subscription input limits</h3>}
    {policy.limits?.map(limit=>{
      const draft=drafts.find(item=>item.provider===limit.provider);
      return <fieldset key={limit.provider}><legend>{limit.provider}</legend>
        <Facts data={{maximumWords:limit.maximumWords,maximumSerializedBytes:limit.maximumSerializedBytes,source:inputLimitSource(limit.source),
          installationMaximumWords:limit.ceilingWords,installationMaximumSerializedBytes:limit.ceilingSerializedBytes}}/>
        {policy.saved!==undefined && <>
          <label><input type="checkbox" checked={!!draft} onChange={event=>edit(limit.provider,event.target.checked?
            {provider:limit.provider,words:String(limit.maximumWords),bytes:String(limit.maximumSerializedBytes)}:undefined)}/>
            Override input limits for {limit.provider}</label>
          {draft && <>
            <label>Maximum input words<input type="number" min="1" max={limit.ceilingWords} value={draft.words}
              onChange={event=>edit(limit.provider,{...draft,words:event.target.value})}/></label>
            <label>Maximum serialized input bytes<input type="number" min="1" max={limit.ceilingSerializedBytes} value={draft.bytes}
              onChange={event=>edit(limit.provider,{...draft,bytes:event.target.value})}/></label>
          </>}
        </>}
      </fieldset>;
    })}
    {limitsChanged && !valid && <p role="status">Enter positive whole numbers within the installation input limits.</p>}
    <Confirm label="Save provider restriction" disabled={same && !limitsChanged || limitsChanged && !valid || !!change.result} action={save}>
      <p>{preserveEligibility ? 'Keep the current workspace provider eligibility.' :
        allow.length ? 'Limit this workspace to '+allow.join(', ')+'.' : 'Deny all provider dispatches in this workspace.'}</p>
      {limitsChanged && <p>Apply the workspace subscription input limits shown above.</p>}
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
