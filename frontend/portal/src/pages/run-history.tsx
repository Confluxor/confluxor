import {useState} from 'react';
import {ApiError,rows,uuid} from '../api';
import {useRead} from '../session';
import {Facts,Feedback,Panel} from '../ui';

const kinds=new Set(['Opened','FollowUp','Assigned','Answered','Cancelled','Registered','Superseded','Dispatched']);
const pageSize=50;
const invalid=()=>new ApiError(0,'Run history could not be verified.');
export function historyEntries(raw:unknown,after:number|null) {
  const events=rows(raw);
  if(events.length>(after===null?4096:pageSize))throw invalid();
  let previous=after??0;
  return events.map(({id,kind,version,recordedAt,actor,revision})=>{
    if(!uuid(id) || typeof kind!=='string' || !kinds.has(kind) || typeof version!=='number' ||
       !Number.isSafeInteger(version) || version<=previous || typeof recordedAt!=='string' ||
       !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(recordedAt) ||
       !Number.isFinite(Date.parse(recordedAt)) || !(actor===null || uuid(actor)) ||
       typeof revision!=='string' || !revision)throw invalid();
    previous=version;
    return {id,kind,version,recordedAt,actor,revision};
  });
}
export function RunHistory({path}:{path:string}) {
  const [cursors,setCursors]=useState<number[]>([]);
  const after=cursors.at(-1)??null;
  const legacy=useRead(after===null?path:null,value=>historyEntries(value,null));
  const capacity=legacy.error instanceof ApiError && legacy.error.status===429;
  const cursor=after??(capacity?0:null);
  const paged=useRead(cursor===null?null:path+'?afterVersion='+cursor+'&limit='+pageSize,value=>historyEntries(value,cursor));
  const view=cursor===null?legacy:paged;
  const events=view.error?undefined:view.data;
  const next=events?.length===pageSize?events[pageSize-1]!.version:null;
  return <Panel title="Run history">
    <Feedback error={view.error} pending={view.isPending}/>
    {events && <>
      {events.length===0 && <p>No further run events.</p>}
      {events.map(event=><details key={event.id}><summary>{event.kind} · {event.recordedAt}</summary><Facts data={event}/></details>)}
      {cursor===null && <button type="button" onClick={()=>setCursors([0])}>Read history in pages</button>}
      {cursor!==null && <div className="actions">
        {cursor>0 && <button type="button" onClick={()=>setCursors(previous=>previous.slice(0,-1))}>Previous history page</button>}
        {next!==null && <button type="button" onClick={()=>setCursors(previous=>[...(previous.length?previous:[0]),next])}>Next history page</button>}
      </div>}
    </>}
  </Panel>;
}
