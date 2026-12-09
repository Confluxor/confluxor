import {act,cleanup,fireEvent,render,screen,waitFor} from '@testing-library/react';
import {afterEach,expect,it,vi} from 'vitest';
import {InstallationAdministration,installationGrants,useInstallation} from '../src/pages/installation';
import {modelPage,ProviderModels} from '../src/pages/provider-models';
import {createScope,DataScope} from '../src/session';

const actor='10000000-0000-0000-0000-000000000002';
const registry='installation.providers.read', discover='installation.providers.discover';
const provider='model-catalog', r={id:provider,enabled:false,modelDiscovery:'Supported',configuredModel:null,funding:'Local',location:'InsideDeployment'};
const result={provider,models:[{id:'model/version:3',model:'new_id-1'}],hasMore:true};
const json=(a:unknown,status=200)=>new Response(JSON.stringify(a),{status});
const manifest=(ops:string[],revision='a'.repeat(64))=>({principal:actor,workspace:null,identityKind:'user',authorizationVersion:1,
  installationGrants:ops.map(operation=>({operation,scope:'installation',revision}))});
afterEach(()=>{cleanup();vi.restoreAllMocks();});
it.each([{provider:'elsewhere'},{hasMore:1},{models:null},{models:Array.from({length:65},(_,i)=>({id:'m'+i,model:'m'}))},
  {models:[{id:'bad path',model:'m'}]},{models:[{id:1,model:'m'}]},{models:[{id:'a',model:3}]},{models:[{id:'a',model:'@private'}]},
  {models:[result.models[0],result.models[0]]}])('rejects unverified model identifiers or catalog scope %#',change=>{
  expect(()=>modelPage({...result,...change},provider)).toThrow();
});
it('returns only public identifiers from the requested registry entry',()=>{
  expect(modelPage({...result,models:[{...result.models[0],secret:'private',endpoint:'private'}]},provider)).toEqual(result);
  expect(()=>modelPage(result,'../route')).toThrow();
  expect(()=>installationGrants(manifest([registry,registry]),actor)).toThrow();
  expect(installationGrants(manifest([discover]),actor)).toEqual(new Set());
});
function mount(options:{grants?:string[];enrolled?:boolean;revision?:string},onDiscover:()=>Promise<Response>){
  const calls:string[]=[];
  const user={secret:'synthetic',canReadIdentity:true,principal:actor,life:new AbortController()};
  vi.spyOn(globalThis,'fetch').mockImplementation(async(input,init)=>{
    const path=new URL(String(input)).pathname;calls.push(path);
    if(path.endsWith('/capabilities'))return json(manifest(options.grants??[registry,discover],options.revision));
    if(path.endsWith('/providers'))return json({providers:[{...r,...(options.enrolled===undefined ? {} : {discoveryEnabled:options.enrolled})}]});
    expect(path).toBe('/api/v1/platform/providers/'+provider+'/models');expect(init?.method).toBe('POST');expect(init?.body).toBeUndefined();
    return onDiscover();
  });
  function App(){const access=useInstallation(user);return access?<InstallationAdministration access={access}/>:null;}
  render(<App/>);return calls;
}
it.each([{grants:[registry],enrolled:true},{grants:[registry,discover],enrolled:false},{grants:[registry,discover]}])('requires explicit discovery enrollment and authority %#',async options=>{
  const calls=mount(options,async()=>json(result));await screen.findByText(provider);
  expect(screen.queryByRole('button',{name:/Discover models/})).toBeNull();expect(calls.some(p=>p.endsWith('/models'))).toBe(false);
});
it('allows an explicit metadata-only operation and discards a previous page before any retry',async()=>{
  let reply=()=>json(result);
  const calls=mount({enrolled:true},async()=>reply());const button=await screen.findByRole('button',{name:/Discover models/});
  expect(calls.some(p=>p.endsWith('/models'))).toBe(false);fireEvent.click(button);
  await screen.findByText('new_id-1');await screen.findByText('Additional provider results exist beyond this page.');
  reply=()=>json({...result,models:[],hasMore:false});fireEvent.click(button);
  await screen.findByText('The provider returned no visible models.');expect(screen.queryByText('new_id-1')).toBeNull();
  reply=()=>json({},503);fireEvent.click(button);await screen.findByRole('alert');
  expect(screen.queryByText('The provider returned no visible models.')).toBeNull();
  expect(calls.filter(path=>path.endsWith('/models'))).toHaveLength(3);
});
it('rejects replaced grant revisions before discovery even if both operation names still match',async()=>{
  const options={enrolled:true,revision:'a'.repeat(64)};const calls=mount(options,async()=>json(result));
  const button=await screen.findByRole('button',{name:/Discover models/});options.revision='b'.repeat(64);
  fireEvent.click(button);await waitFor(()=>expect(screen.queryByRole('button',{name:/Discover models/})).toBeNull());
  expect(calls.some(p=>p.endsWith('/models'))).toBe(false);
});
it('drops a pending catalogue when the current access disappears',async()=>{
  let finish!:(response:Response)=>void;
  const options={enrolled:true,grants:[registry,discover]};mount(options,()=>new Promise(resolve=>{finish=resolve;}));
  const button=await screen.findByRole('button',{name:/Discover models/});fireEvent.click(button);
  await waitFor(()=>expect(finish).toBeDefined());options.grants=[registry];act(()=>window.dispatchEvent(new Event('focus')));
  await waitFor(()=>expect(screen.queryByRole('button',{name:/Discover models/})).toBeNull());
  await act(async()=>finish(json(result)));expect(screen.queryByText('new_id-1')).toBeNull();
});
it('conceals invalid registered provider paths',()=>{
  const {scope}=createScope('synthetic','',()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><ProviderModels provider="../other"/></DataScope>);
  expect(screen.queryByRole('button')).toBeNull();
});
