import {cleanup,fireEvent,render,screen,waitFor} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {createScope,DataScope} from '../src/session';
import {RunHistory,historyEntries} from '../src/pages/run-history';
const id=(n:number)=>'13000000-0000-0000-0000-'+String(n).padStart(12,'0');
const stamp='2026-12-09T11:12:13.7654321+00:00';
const event=(version:number)=>({id:id(version),kind:'Registered',version,recordedAt:stamp,actor:null,revision:'issue-17'});
const path='/api/v1/workspaces/'+id(1)+'/backlog/'+id(2)+'/runs/'+id(3)+'/history';
const json=(data:unknown,status=200)=>new Response(JSON.stringify(data),{status});
afterEach(()=>{cleanup();vi.restoreAllMocks();});
function mount(read:(url:URL)=>Response) {
  vi.spyOn(globalThis,'fetch').mockImplementation(async input=>read(new URL(String(input))));
  const {scope}=createScope('synthetic',id(1),()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><RunHistory path={path}/></DataScope>);
}
it.each([{id:null},{kind:1},{kind:'Other'},{version:null},{version:1.1},{version:0},{recordedAt:null},{recordedAt:'private'},{recordedAt:'2026-33-90T99:88:55Z'},
  {actor:'unknown'},{revision:null},{revision:''}])('rejects an unsupported checkpoint property %#',change=>{
  expect(()=>historyEntries([{...event(1),...change}],null)).toThrow();
});
it('rejects duplicate, preceding, non-array and oversized pages and excludes unrelated private properties',()=>{
  expect(()=>historyEntries([event(1),event(1)],null)).toThrow();
  expect(()=>historyEntries([event(1)],1)).toThrow();
  expect(()=>historyEntries(null,0)).toThrow();
  expect(()=>historyEntries(Array(51).fill(event(1)),0)).toThrow();
  expect(()=>historyEntries(Array(4097).fill(event(1)),null)).toThrow();
  const authorized={...event(7),actor:id(8)};
  expect(historyEntries([{...authorized,answer:'private input'}],2)).toEqual([authorized]);
});
it('keeps the historical unpaged journey and consumes the exact next version when capacity requires pages',async()=>{
  let revoked=false;
  const requests:string[]=[];
  mount(url=>{
    requests.push(url.search);
    if(revoked)return json({},404);
    if(!url.search)return json({},429);
    return json(url.searchParams.get('afterVersion')==='0'?Array.from({length:50},(_,i)=>event(i+4)):[]);
  });
  const next=await screen.findByRole('button',{name:'Next history page'});
  expect(requests).toEqual(['','?afterVersion=0&limit=50']);
  fireEvent.click(next);
  await screen.findByText('No further run events.');
  expect(requests.at(-1)).toBe('?afterVersion=53&limit=50');
  revoked=true;fireEvent.click(screen.getByRole('button',{name:'Previous history page'}));
  await screen.findByRole('alert');
  expect(screen.queryByText('No further run events.')).toBeNull();
});
it('allows explicit paging, keeps oversized single rows withheld and does not retry concealed history',async()=>{
  let reads=0;
  mount(url=>{reads++;return url.search?json({},429):json([event(1)]);});
  await screen.findByText('Registered · '+stamp);
  fireEvent.click(screen.getByRole('button',{name:'Read history in pages'}));await screen.findByRole('alert');
  await waitFor(()=>expect(reads).toBe(2));expect(screen.queryByText('Registered · '+stamp)).toBeNull();
});
