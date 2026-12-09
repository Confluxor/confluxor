import {ApiError,query,record,rows,sameId,uuid,version,workspacePath} from '../api';
import {useRead,useScope} from '../session';
import {Feedback,Panel,Table} from '../ui';

const reasons=new Set('None InvalidInput MissingCapacity MissingEstimate CapacityExhausted NotEligible LeaseExpired StaleLease AttemptLimit UnknownConsumption UncertainDispatch ResourceOverrun PolicyDenied PolicyDeferred WorkUnavailable Replay Cancelled'.split(' '));
const utc=(v:unknown):v is string=>typeof v==='string' && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(v) && Number.isFinite(Date.parse(v));
const invalid=()=>new ApiError(0,'Personal recovery cases could not be verified.');
export function currentCases(raw:unknown,workspace:string,task:string,run:string) {
  const page=record(raw);
  if (!sameId(page.workspace,workspace) || !sameId(page.task,task) || !sameId(page.run,run) ||
      !utc(page.watermark) || page.nextAfter!==null || page.coverage!=='current-personal-run-dispatches' ||
      page.suppression!=='unattributed-and-other-recipients-excluded')throw invalid();
  let prior='';
  const entries=rows(page.rows).map(({job,dispatch,version:revision,reason,openedAtUtc})=>{
    if(!uuid(job) || job.toLowerCase()<=prior || !uuid(dispatch) || !version(revision) || revision<1 ||
        typeof reason!=='string' || !reasons.has(reason) || !utc(openedAtUtc))throw invalid();
    prior=job.toLowerCase();
    return {job,dispatch,version:revision,reason,openedAtUtc};
  });
  if(entries.length>65)throw invalid();
  return {entries,watermark:page.watermark};
}
export function PersonalCases({task,run}:{task:string;run:string}) {
  const {workspace}=useScope();
  const view=useRead(workspacePath(workspace)+'/self/unresolved'+query({task,run}),v=>currentCases(v,workspace,task,run),{poll:60_000});
  const page=view.error?undefined:view.data;
  return <Panel title="Unresolved dispatches for this run" actions={<button type="button" onClick={()=>void view.refetch()}>Refresh unresolved dispatches</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {page && <>
      <p>Current dispatches requiring reconciliation and attributed to you in this run, observed at {page.watermark}.</p>
      {page.entries.length?<Table caption="Personal dispatches requiring reconciliation" data={page.entries} columns={[
        {key:'job'},{key:'dispatch'},{key:'reason'},{key:'version'},{key:'openedAtUtc',title:'Opened at (UTC)'}]}/>:
      <p>No attributed dispatches currently require reconciliation for this run.</p>}
    </>}
  </Panel>;
}
