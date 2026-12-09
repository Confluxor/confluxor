import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { deploymentSettings, InstallationAdministration, registeredProviders, installationGrants, observedHealth, useInstallation } from '../src/pages/installation';
import { pendingResponse } from './pending-response';

const actor = '10000000-0000-0000-0000-000000000001';
const other = '20000000-0000-0000-0000-000000000002';
const revision = 'b'.repeat(64);
const at = '2026-12-09T10:00:00Z';
const config = 'installation.configuration.read';
const observe = 'installation.observability.read';
const grant = (operation:string) => ({operation,scope:'installation',revision});
const capabilities = (...operations:string[]) => ({principal:actor,identityKind:'user',authorizationVersion:1,workspace:null,installationGrants:operations.map(grant)});
const configuration = {owner:'deployment',revision,admissionEnabled:true,dispatchEnabled:false,publicationEnabled:false,disabledProviders:['fixture-local'],restartRequired:true};
const measure = {observedAt:at,readyWorkers:2,busyWorkers:0,residentBytes:8192,processCpuCores:null,databaseHealth:'Healthy'};
const health = {ready:true,observedAtUtc:at,measurement:measure};
const response = (body:unknown, status=200) => new Response(JSON.stringify(body), {status});
const login = () => ({canReadIdentity:true,principal:actor,secret:'fixture',life:new AbortController()});
function Page({session}:{session:ReturnType<typeof login> | null}) {
  const access = useInstallation(session);
  return access ? <InstallationAdministration access={access}/> : <p>Workspace entry</p>;
}
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it.each([
  {...capabilities(),principal:other}, {...capabilities(),identityKind:'service'}, {...capabilities(),authorizationVersion:2},
  {...capabilities(),workspace:other},{...capabilities(),installationGrants:[{...grant(config),scope:'workspace'}]},
  {...capabilities(),installationGrants:[{...grant(config),revision:-1}]},{...capabilities(),installationGrants:[{...grant(config),operation:null}]},
])('rejects invalid or incorrectly scoped installation capability evidence %#', invalid => {
  expect(() => installationGrants(invalid,actor)).toThrow();
});
it.each([
  {...health,ready:1},{...health,observedAtUtc:''},{...health,measurement:{...measure,observedAt:0}},
  {...health,measurement:{...measure,readyWorkers:-1}},{...health,measurement:{...measure,busyWorkers:0.4}},
  {...health,measurement:{...measure,residentBytes:-1}},{...health,measurement:{...measure,processCpuCores:-3}},
  {...health,measurement:{...measure,processCpuCores:'2'}},{...health,measurement:{...measure,databaseHealth:{state:'hidden'}}},
])('rejects malformed installation observations %#', invalid => {
  expect(() => observedHealth(invalid)).toThrow();
});
it.each([
  {...configuration,owner:'user'},{...configuration,revision:'unknown'},{...configuration,restartRequired:false},
  {...configuration,admissionEnabled:1},{...configuration,dispatchEnabled:null},{...configuration,publicationEnabled:'true'},
  {...configuration,disabledProviders:null},{...configuration,disabledProviders:[{}]},
])('refuses to present unverified installation configuration %#', invalid => {
  expect(() => deploymentSettings(invalid)).toThrow();
});
it('discards unrelated fields from configuration and preserves absent measurements', () => {
  expect(deploymentSettings({...configuration,password:'unrequested data'})).toEqual(configuration);
  expect(observedHealth({...health,measurement:null})).toEqual({ready:true,observedAtUtc:at,measurement:null});
  expect(observedHealth({...health,measurement:{...measure,processCpuCores:0.5,residentBytes:null,readyWorkers:null,busyWorkers:null,databaseHealth:null,workspaceEngineeringContent:'private'}}).measurement)
    .toEqual({...measure,processCpuCores:0.5,residentBytes:null,readyWorkers:null,busyWorkers:null,databaseHealth:null});
  expect(installationGrants(capabilities('unrelated.permission'),actor).size).toBe(0);
});
it('rechecks independent grants without touching workspace endpoints and erases in-flight results on withdrawal', async () => {
  let grants = [config,observe];
  const pending = pendingResponse();
  const calls: string[] = [];
  let pendingSignal: AbortSignal | null | undefined;
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input,init) => {
    const path = new URL(String(input)).pathname;
    calls.push(path);
    expect(init?.cache).toBe('no-store');
    if (path === '/api/v1/session/capabilities') return response(capabilities(...grants));
    if (path === '/api/v1/platform/configuration') return response({...configuration,privateDetails:'Private value'});
    if (path === '/api/v1/platform/observability') { pendingSignal = init?.signal; return pending.promise; }
    throw new Error('Unscoped call');
  });
  const user = login();
  render(<Page session={user}/>);
  await screen.findByText('fixture-local');
  expect(screen.queryByText('Private value')).toBeNull();
  await waitFor(() => expect(pendingSignal).toBeTruthy());
  grants = [];
  fireEvent(window,new Event('focus'));
  await screen.findByText('Workspace entry');
  expect(pendingSignal?.aborted).toBe(true);
  await act(async () => { pending.resolve(response(health)); await pending.promise; });
  expect(screen.queryByText('Healthy')).toBeNull();
  expect(screen.queryByText('fixture-local')).toBeNull();
  expect(calls.filter(path => path.includes('/workspaces'))).toEqual([]);
  expect(calls.filter(path => path.endsWith('/configuration'))).toHaveLength(1);
});
it.each([401,403,404,503])('preserves workspace access when an installation capability request returns %i', async denial => {
  const fetch = vi.spyOn(globalThis,'fetch').mockResolvedValue(response({},denial));
  const session = login();
  render(<Page session={session}/>);
  await waitFor(() => expect(fetch).toHaveBeenCalledTimes(1));
  expect(screen.getByText('Workspace entry')).toBeTruthy();
  expect(session.life.signal.aborted).toBe(false);
});
it('never reads installation data with an unbound identity or workspace-only token', () => {
  const fetch = vi.spyOn(globalThis,'fetch');
  const view = render(<Page session={null}/>);
  view.rerender(<Page session={{...login(),canReadIdentity:false}}/>);
  expect(fetch).not.toHaveBeenCalled();
});
it('handles missing samples and rejects inaccessible projections without granting other scopes', async () => {
  let denied = false;
  const calls: string[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const path = new URL(String(input)).pathname;
    calls.push(path);
    if (path.endsWith('/capabilities')) return response(capabilities(observe));
    return denied ? response({},403) : response({...health,measurement:null});
  });
  render(<Page session={login()}/>);
  await screen.findByText('No retained worker measurement.');
  denied = true;
  fireEvent(window,new Event('focus'));
  await waitFor(() => expect(calls.filter(path => path.endsWith('/observability'))).toHaveLength(2));
  await waitFor(() => expect(screen.queryByRole('region',{name:'Installation health'})).toBeNull());
  expect(calls.some(path => path.endsWith('/configuration'))).toBe(false);
});

const provider = {id:'isolated-local',enabled:true,configuredModel:null,modelDiscovery:'Unknown',funding:'Local',location:'InsideDeployment'};
it.each([ {id:42}, {id:' '}, {enabled:1}, {configuredModel:2}, {configuredModel:''}, {modelDiscovery:'Unrecognized'}, {modelDiscovery:['Supported']}, {funding:'Other'}, {funding:['Local']}, {location:'Other'}, {location:['Unspecified']} ])('rejects malformed provider declarations %#', bad => {
  expect(() => registeredProviders({providers:[{...provider,...bad}]})).toThrow();
});
it('rejects duplicate provider identities and accepts a configured model', () => {
  expect(() => registeredProviders({providers:[provider,provider]})).toThrow();
  expect(registeredProviders({providers:[{...provider,configuredModel:'configured',endpoint:'private'}]})).toEqual([{...provider,configuredModel:'configured'}]);
});
it('projects only granted registration fields and clears them on provider-specific withdrawal', async () => {
  const calls: string[] = [];
  let status = 200;
  vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const path = new URL(String(input)).pathname; calls.push(path);
    if (path.endsWith('/capabilities')) return response(capabilities('installation.providers.read'));
    return response({providers:[{...provider,credentialReference:'synthetic private field'}]},status);
  });
  render(<Page session={login()}/>);
  await screen.findByText(provider.id);
  expect(screen.queryByText('synthetic private field')).toBeNull();
  status = 403; fireEvent(window,new Event('focus'));
  await waitFor(() => expect(calls.filter(path => path.endsWith('/providers'))).toHaveLength(2));
  await waitFor(() => expect(screen.queryByRole('region',{name:'Registered providers'})).toBeNull());
  expect(new Set(calls)).toEqual(new Set(['/api/v1/session/capabilities','/api/v1/platform/providers']));
});

it.each(['withdrawn','unavailable','replaced'])('rechecks a mutating grant before posting when the session declaration is %s',async condition => {
  const stage='installation.configuration.stage', rollback='installation.configuration.rollback';
  const session=login();
  let stale=false;
  const writes:string[]=[];
  vi.spyOn(globalThis,'fetch').mockImplementation(async(input,init)=>{
    const path=new URL(String(input)).pathname;
    if(path.endsWith('/capabilities')){
      if(!stale)return response(capabilities(config,stage));
      if(condition==='unavailable')return response({},503);
      return response(condition==='replaced'?capabilities(config,rollback):capabilities());
    }
    if(path.endsWith('/configuration'))return response(configuration);
    if(path.endsWith('/lifecycle'))return response({owner:'managed',version:0,loadedVersion:0,baseRevision:revision,
      runningRevision:revision,selected:null,latest:null,rollbackVersions:[]});
    if(init?.method==='POST')writes.push(path);
    return response({},403);
  });
  render(<Page session={session}/>);
  fireEvent.click(await screen.findByRole('button',{name:'View configuration lifecycle'}));
  const button=await screen.findByRole('button',{name:'Stage settings'});
  HTMLDialogElement.prototype.showModal=function(){this.open=true;};
  HTMLDialogElement.prototype.close=function(){this.open=false;};
  fireEvent.click(button);stale=true;
  fireEvent.click(screen.getByRole('button',{name:'Confirm'}));
  await screen.findByText('Workspace entry');
  expect(writes).toEqual([]);
});
