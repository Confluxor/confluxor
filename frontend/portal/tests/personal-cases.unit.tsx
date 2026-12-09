import {cleanup,fireEvent,render,screen} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {DataScope,createScope} from '../src/session';
import {PersonalCases,currentCases} from '../src/pages/personal-cases';

const id=(n:number)=>'20000000-0000-0000-0000-'+String(n).padStart(12,'0');
const [workspace,task,run]=[id(21),id(22),id(23)] as const;
const now='2026-12-09T12:22:00+00:00';
const row=(n:number)=>({job:id(n),dispatch:id(n+1000),reason:'UncertainDispatch',version:9,openedAtUtc:now});
const base={workspace,task,run,rows:[row(1)],coverage:'current-personal-run-dispatches',
  suppression:'unattributed-and-other-recipients-excluded',watermark:now,nextAfter:null};
const read=(raw:unknown)=>currentCases(raw,workspace,task,run);
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it.each([{workspace:id(90)},{task:id(90)},{run:id(90)},{watermark:false},{watermark:'unobserved'},
  {watermark:'2026-99-09T12:22:00Z'},{nextAfter:id(2)},{coverage:'all'},{suppression:null},{rows:null},
  {rows:[row(2),row(1)]},{rows:[row(1),row(1)]},{rows:Array.from({length:66},(_,i)=>row(i+1))}])
('rejects an unbound or excessive personal case projection %#',change=>expect(()=>read({...base,...change})).toThrow());
it.each([{job:'bad'},{dispatch:null},{version:1.5},{version:0},{reason:3},{reason:'Hidden'},
  {openedAtUtc:'unknown'}])('rejects ambiguous case details %#',change=>
  expect(()=>read({...base,rows:[{...row(1),...change}]})).toThrow());
it('returns only the permitted case fields and admits a complete maximum-size result',()=>{
  expect(read({...base,rows:[{...row(1),credential:'excluded'}]}).entries).toEqual([row(1)]);
  expect(read({...base,rows:Array.from({length:65},(_,i)=>row(i+1))}).entries).toHaveLength(65);
});
it('removes resolved cases and conceals the previous table when current authority is withdrawn',async()=>{
  let open=true;
  let authorized=true;
  vi.spyOn(globalThis,'fetch').mockImplementation(async input=>{
    const url=new URL(String(input));
    expect(url.pathname).toBe('/api/v1/workspaces/'+workspace+'/self/unresolved');
    expect(Object.fromEntries(url.searchParams)).toEqual({task,run});
    return new Response(JSON.stringify({...base,rows:open?[row(1)]:[]}),{status:authorized?200:404});
  });
  const {scope}=createScope('synthetic',workspace,()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><PersonalCases task={task} run={run}/></DataScope>);
  const refresh=()=>fireEvent.click(screen.getByRole('button',{name:'Refresh unresolved dispatches'}));
  await screen.findByRole('table');open=false;refresh();
  await screen.findByText('No attributed dispatches currently require reconciliation for this run.');
  open=true;refresh();await screen.findByRole('table');
  authorized=false;refresh();await screen.findByRole('alert');expect(screen.queryByRole('table')).toBeNull();
});
