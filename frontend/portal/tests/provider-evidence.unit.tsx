import { createHash, webcrypto } from 'node:crypto';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { InstallationAdministration, installationGrants, useInstallation } from '../src/pages/installation';
import { modelQualification, ProviderModelQualification } from '../src/pages/provider-model-qualification';
import { modelReceipt } from '../src/pages/provider-models';
import { credentialSelection, validationReceipt } from '../src/pages/credential-references';
import { createScope, DataScope } from '../src/session';

const actor = '00000000-0000-0000-0000-000000000001';
const version = '00000000-0000-0000-0000-000000000002';
const operation = '00000000-0000-0000-0000-000000000003';
const provider = 'gateway-fixture';
const model = 'selected/revision:3';
const now = '2026-12-09T12:00:00+00:00';
const expires = '2026-12-09T12:30:00+00:00';
const registry = 'installation.providers.read';
const discover = 'installation.providers.discover';
const credRead = 'installation.credentials.read';
const credValidate = 'installation.credentials.validate';
const custody = 'installation.credentials.verify-custody';
const entry = { ref:'a'.repeat(64), provider, mechanism:'gateway-bearer', purposes:['gateway-inference'],
  recipient:'b'.repeat(64), version, state:'enrolled', upstreamValidity:'unknown', expiresAtUtc:null,
  qualifiedAtUtc:null, routeQualifiedAtUtc:now, routeExpiresAtUtc:expires, receipt:'d'.repeat(64), owner:'deployment' };
const responseBody = { version:1, provider, model, modelRevision:'approved-v1', status:'current',
  requirement:'independent-review', observedAtUtc:now, routeStatusExpiresAtUtc:expires };
const page = { provider, models:[{ id:'observer/model:5', model:'unqualified-catalogue-entry' }], hasMore:false };
const catalogue = { version:1, ...page, source:'approved-catalogue', observedAtUtc:now, expiresAtUtc:expires,
  sourceRevision:version, pageSha256:createHash('sha256').update(JSON.stringify(page)).digest('hex'), receipt:'e'.repeat(64) };
const row = { id:provider, configuredModel:model, modelDiscovery:'Unsupported', funding:'Local', location:'InsideDeployment',
  enabled:true, discoveryEnabled:true, discoveryReceiptVersion:1, modelQualificationAvailable:true };
const cap = (grants:string[], changed?:string) => ({ principal:actor, identityKind:'user', authorizationVersion:1, workspace:null,
  installationGrants:grants.map(operation=>({ operation, scope:'installation', revision:(changed===operation?'b':'a').repeat(64) })) });
const json = (value:unknown,status=200) => new Response(JSON.stringify(value),{status});
afterEach(()=>{cleanup();vi.restoreAllMocks();vi.unstubAllGlobals();});

function admin(options:{grants?:string[]; row?:typeof row|Record<string,unknown>; revision?:string},
  other:(path:URL,init?:RequestInit)=>Promise<Response>|Response){
  const calls:string[]=[];
  const session={principal:actor,canReadIdentity:true,secret:'synthetic-session',life:new AbortController()};
  vi.spyOn(globalThis,'fetch').mockImplementation(async(input,init)=>{
    const url=new URL(String(input));calls.push(url.pathname);
    if(url.pathname.endsWith('/capabilities'))return json(cap(options.grants??[registry,discover], options.revision));
    if(url.pathname.endsWith('/providers'))return json({providers:[options.row??row]});
    if(url.pathname.endsWith('/credential-references'))return json({references:[entry]});
    if(url.pathname.endsWith('/'+entry.ref))return json(entry);
    return other(url,init);
  });
  function App() {
    const access=useInstallation(session);
    return access?<InstallationAdministration access={access}/>:null;
  }
  render(<App/>);
  return calls;
}

it('requires exact provider and credential read grants for private custody at one activation',()=>{
  expect(installationGrants(cap([registry,custody]),actor).has(custody)).toBe(false);
  expect(installationGrants(cap([credRead,custody]),actor).has(custody)).toBe(false);
  expect(installationGrants(cap([registry,credRead,custody],custody),actor).has(custody)).toBe(false);
  expect(installationGrants(cap([registry,credRead,credValidate]),actor).has(custody)).toBe(false);
  expect(installationGrants(cap([registry,credRead,custody]),actor).has(custody)).toBe(true);
  expect(installationGrants(cap([registry,discover],discover),actor).has(discover)).toBe(false);
});

it('invokes only the exact separately granted local custody operation and clears success on refusal',async()=>{
  let status=200;
  let body:Record<string,unknown>|undefined;
  const calls=admin({grants:[registry,credRead,custody]},(url,init)=>{
    expect(url.pathname).toBe('/api/v1/platform/credential-references/'+entry.ref+'/custody-verification');
    expect(init?.method).toBe('POST');
    body=JSON.parse(String(init?.body));
    return json({operation:body!.operation,ref:entry.ref,version,receipt:entry.receipt,state:'custody-verified',
      upstreamValidity:'unknown',envelope:'unexpected-private-value'},status);
  });
  fireEvent.change(await screen.findByLabelText('Enrolled provider'),{target:{value:entry.ref}});
  const button=await screen.findByRole('button',{name:'Verify local credential custody'});
  expect(screen.queryByRole('button',{name:'Validate selected credential metadata'})).toBeNull();
  expect(calls.some(path=>path.endsWith('/custody-verification'))).toBe(false);
  fireEvent.click(button);
  await screen.findByText('Local custody verified for this version.');
  expect(body).toEqual({operation:expect.stringMatching(/^[a-f0-9-]{36}$/),action:'validate-custody',
    expectedVersion:version,expectedReceipt:entry.receipt});
  expect(screen.queryByText('unexpected-private-value')).toBeNull();
  status=409;
  fireEvent.click(button);
  await screen.findByRole('alert');
  expect(screen.queryByText('Local custody verified for this version.')).toBeNull();
});

it.each([{state:'selection-validated'},{upstreamValidity:'valid'},{upstreamValidity:null},{ref:'9'.repeat(64)},
  {version:actor},{operation:actor},{receipt:'9'.repeat(64)}])('rejects a custody receipt for a different purpose or selection %#',change=>{
  expect(()=>validationReceipt({operation,ref:entry.ref,version,receipt:entry.receipt,state:'custody-verified',
    upstreamValidity:'unknown',...change},operation,credentialSelection(entry),'custody')).toThrow();
});

it.each([{version:2},{source:'executor'},{observedAtUtc:'never'},{expiresAtUtc:now},{expiresAtUtc:'bad'},{hasMore:true},
  {sourceRevision:null},{receipt:'1'},{receipt:'A'.repeat(64)},{pageSha256:false},{source:'registered-adapter'},
  {source:'registered-adapter',expiresAtUtc:null}])('rejects malformed or overclaimed page evidence %#',change=>{
  expect(()=>modelReceipt({...catalogue,...change},provider)).toThrow();
});

it('makes one bodyless scoped receipt request and rejects a response with mismatched page bytes',async()=>{
  vi.stubGlobal('crypto',webcrypto);
  let pageSha256=catalogue.pageSha256;
  const calls=admin({},(url,init)=>{
    expect(url.pathname).toBe('/api/v1/platform/providers/'+provider+'/models/receipt');
    expect(init?.method).toBe('POST');
    expect(init?.body).toBeUndefined();
    return json({...catalogue,pageSha256});
  });
  const button=await screen.findByRole('button',{name:'Discover models for '+provider});
  expect(calls.some(path=>path.endsWith('/models/receipt'))).toBe(false);
  fireEvent.click(button);
  await screen.findByText(catalogue.receipt,{selector:'code'});
  expect(screen.getByText('Approved catalogue')).toBeTruthy();
  expect(screen.getByText('unqualified-catalogue-entry')).toBeTruthy();
  expect(screen.queryByRole('button',{name:/Dispatch|Register.*catalogue-entry/})).toBeNull();
  pageSha256='0'.repeat(64);
  fireEvent.click(button);
  await screen.findByRole('alert');
  expect(screen.queryByText(catalogue.receipt)).toBeNull();
  expect(screen.queryByText('unqualified-catalogue-entry')).toBeNull();
  expect(calls.filter(path=>path.endsWith('/models/receipt'))).toHaveLength(2);
});

it('labels the typed adapter observation without claiming an upstream expiry',async()=>{
  vi.stubGlobal('crypto',webcrypto);
  admin({},()=>json({...catalogue,source:'registered-adapter',expiresAtUtc:null,sourceRevision:null}));
  fireEvent.click(await screen.findByRole('button',{name:'Discover models for '+provider}));
  await screen.findByText('Registered adapter');
  expect(screen.queryByText(expires)).toBeNull();
});

it.each([{version:2},{provider:'unrelated'},{model:'unqualified-catalogue-entry'},{modelRevision:'private value'},
  {modelRevision:5},{modelRevision:null},{requirement:'not-an-approved-requirement'},{status:'qualified'},
  {observedAtUtc:'yesterday'},{routeStatusExpiresAtUtc:'yesterday'},{routeStatusExpiresAtUtc:now}])
('denies unsupported or cross-model qualification observation %#',change=>{
  expect(()=>modelQualification({...responseBody,...change},provider,model)).toThrow();
});

it('requests qualification separately for the exact running model and removes prior success on refusal',async()=>{
  let outcome:unknown={...responseBody,endpoint:'private-address',reviewSha256:'private-evidence'};
  let status=200;
  const calls=admin({grants:[registry]},(url,init)=>{
    expect(url.pathname).toBe('/api/v1/platform/providers/model-qualification');
    expect(url.searchParams.get('provider')).toBe(provider);
    expect(init?.body).toBeUndefined();
    return json(outcome,status);
  });
  const button=await screen.findByRole('button',{name:'Check model qualification for '+provider});
  expect(screen.queryByRole('button',{name:/Discover models/})).toBeNull();
  expect(calls.some(path=>path.endsWith('/model-qualification'))).toBe(false);
  fireEvent.click(button);
  await screen.findByText('Independent review');
  expect(screen.getByText('Current')).toBeTruthy();
  expect(screen.queryByText('private-address')).toBeNull();
  expect(screen.queryByText('private-evidence')).toBeNull();
  outcome={...responseBody,modelRevision:null,requirement:'signed-route',status:'unavailable'};
  fireEvent.click(button);
  await screen.findByText('No current qualification');
  expect(screen.getByText('Signed route')).toBeTruthy();
  status=403;
  fireEvent.click(button);
  await screen.findByRole('alert');
  expect(screen.queryByText('No current qualification')).toBeNull();
});

it('withholds a late qualification response after installation access ends',async()=>{
  const options={grants:[registry]};
  let finish!:(response:Response)=>void;
  admin(options,()=>new Promise(resolve=>{finish=resolve;}));
  fireEvent.click(await screen.findByRole('button',{name:/Check model qualification/}));
  await waitFor(()=>expect(finish).toBeDefined());
  options.grants=[];
  act(()=>window.dispatchEvent(new Event('focus')));
  await waitFor(()=>expect(screen.queryByRole('button',{name:/Check model qualification/})).toBeNull());
  await act(async()=>finish(json(responseBody)));
  expect(screen.queryByText('Independent review')).toBeNull();
});

it('reports the installed personal subscription catalogue as its own qualification',async()=>{
  let status='current';
  admin({grants:[registry]},()=>json({...responseBody,modelRevision:null,
    requirement:'personal-installed-subscription-catalogue-v1',status}));
  const button=await screen.findByRole('button',{name:'Check model qualification for '+provider});
  fireEvent.click(button);
  await screen.findByText('Installed personal subscription catalogue');
  expect(screen.getByText('Current')).toBeTruthy();
  expect(screen.queryByRole('alert')).toBeNull();
  expect(screen.queryByText('Signed route')).toBeNull();
  expect(screen.queryByText('Independent review')).toBeNull();
  status='unavailable';
  fireEvent.click(button);
  await screen.findByText('No current qualification');
  expect(screen.queryByText('Current')).toBeNull();
});

it('refuses to compose a path from an invalid provider or unknown model',()=>{
  const {scope}=createScope('fixture','',()=>{},new AbortController().signal);
  render(<DataScope scope={scope}><ProviderModelQualification provider="../outside" model={model}/>
    <ProviderModelQualification provider={provider} model=""/></DataScope>);
  expect(screen.queryByRole('button')).toBeNull();
});
