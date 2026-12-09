import { useRef, useState } from 'react';
import { ApiError, record, sameId, workspacePath } from '../api';
import { useAction } from '../session';
import { Confirm, Feedback } from '../ui';
import { setupName } from './personal-setup';

type Intent = { version:1; operation:string; expectedRevision:number; expectedPolicy:string; displayName:string };
export function nameReceipt(raw:unknown,workspace:string,intent:Intent) {
  const result=record(raw);
  if (!sameId(result.workspace,workspace) || !sameId(result.operation,intent.operation) ||
      result.revision!==intent.expectedRevision+1) throw new ApiError(0,'The workspace name receipt could not be verified.');
  return {revision:result.revision,operation:intent.operation};
}
export function WorkspaceName({workspace,revision,policy,name}:{workspace:string;revision:number;policy:string;name?:string}) {
  const [draft,setDraft]=useState(name ?? '');
  const previous=useRef<Intent|null>(null);
  const {busy,result,error,run}=useAction<ReturnType<typeof nameReceipt>>();
  const normalized=setupName(draft);
  const changed=normalized!==null && normalized!==name;
  function save(){
    if(!normalized || !changed)return;
    const intent:Intent=previous.current?.displayName===normalized ? previous.current :
      {version:1,operation:crypto.randomUUID(),expectedRevision:revision,expectedPolicy:policy,displayName:normalized};
    previous.current=intent;
    void run(request=>request(workspacePath(workspace)+'/settings/display-name',value=>nameReceipt(value,workspace,intent),{method:'POST',body:intent}));
  }
  return <fieldset disabled={busy}><legend>Workspace display name</legend>
    <label>New workspace display name<input maxLength={128} value={draft} onChange={e=>setDraft(e.target.value)}/></label>
    {draft && !normalized && <p role="alert">Use up to 128 characters without control or formatting characters.</p>}
    <Confirm label="Save workspace name" disabled={!changed || !!result} action={save}>
      <p>Set the workspace display name to {normalized} at revision {revision}.</p>
    </Confirm>
    <Feedback error={error} pending={busy}/>
    {result && <p role="status">Workspace name recorded at revision {result.revision}.</p>}
  </fieldset>;
}
