import {cleanup,fireEvent,render,screen} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {DataScope,createScope} from '../src/session';
import {PersonalGovernance,personalEvidence} from '../src/pages/personal-governance';

const id=(i:number) => '10000000-0000-0000-0000-'+String(i).padStart(12,'0');
const [w,t,r]=[id(40),id(41),id(42)] as const;
const stamp='2026-12-09T12:22:00+00:00';
const row=(i:number) => ({request:id(i),rule:'EngineeringAdmission',outcome:'Allowed',observedAtUtc:stamp});
const base={workspace:w,task:t,run:r,watermark:stamp,rows:[row(1)],nextAfter:null,
  coverage:'operational-window-personal-run-decisions',suppression:'unattributed-and-other-recipients-excluded'};
const read=(raw:unknown,after?:string) => personalEvidence(raw,w,t,r,after);
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it.each([{workspace:id(3)},{task:id(3)},{run:id(3)},{coverage:'all'},{suppression:null},{watermark:0},
  {watermark:'tomorrow'},{watermark:'2026-99-00T00:00:00Z'},{rows:null},{nextAfter:id(1)},{rows:[row(1),row(1)]},
  {rows:Array.from({length:26},(_,i)=>row(i+1))}])('rejects mismatched scope, retention or cursor %#',change=>{
  expect(()=>read({...base,...change})).toThrow();
});
it.each([{request:'invalid'},{rule:1},{rule:'SecretToken'},{outcome:2},{outcome:'Maybe'},{observedAtUtc:'11:30'}])('rejects unverified row fields %#',change=>{
  expect(()=>read({...base,rows:[{...row(1),...change}]})).toThrow();
});
it('requires strict progress and bounds the cursor to the last visible request',()=>{
  const envelope={...base,rows:Array.from({length:25},(_,i)=>row(i+1)),nextAfter:id(25)};
  expect(read(envelope).next).toBe(id(25));
  expect(()=>read({...envelope,nextAfter:'invalid'})).toThrow();
  expect(()=>read({...envelope,nextAfter:id(26)})).toThrow();
  expect(()=>read(base,id(1))).toThrow();
  expect(read({...base,rows:[{...row(1),privateDetail:'untrusted'}]}).entries).toEqual([row(1)]);
});
it('pages exact personal decisions and removes prior evidence after withdrawal',async()=>{
  let withdrawn=false;
  const seen:string[]=[];
  vi.spyOn(globalThis,'fetch').mockImplementation(async input=>{
    const url=new URL(String(input));seen.push(url.search);
    const page=url.searchParams.has('after') ? {...base,rows:[]} :
      {...base,rows:Array.from({length:25},(_,i)=>row(i+1)),nextAfter:id(25)};
    return new Response(JSON.stringify(page),{status:withdrawn?404:200});
  });
  const {scope}=createScope('synthetic',w,()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><PersonalGovernance task={t} run={r}/></DataScope>);
  await screen.findByRole('table');fireEvent.click(screen.getByRole('button',{name:'Next decisions'}));
  await screen.findByText('No matching decisions remain in the operational window on this page.');
  expect(seen.at(-1)).toContain('after='+id(25));
  fireEvent.click(screen.getByRole('button',{name:'First decisions'}));await screen.findByRole('table');
  withdrawn=true;fireEvent.click(screen.getByRole('button',{name:'Refresh personal evidence'}));
  await screen.findByRole('alert');expect(screen.queryByRole('table')).toBeNull();
});
