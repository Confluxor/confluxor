import { deferredPanel } from './deferred-panel';
import { lazy, Suspense, useEffect, useState } from 'react';
import { ApiError, digest, record, rows, sameId, scopedRequest, uuid, version } from '../api';
import { createScope, DataScope, useRead } from '../session';
import { Facts, Feedback, Panel, Table } from '../ui';

import { engineeringChanges, engineeringRead, incidentGrant, providerConfigurationGrant, providerRegistrationRead, providerRegistrationManage, routingRead, routingManage, queueGrant, trustGrant, teamWorkspaceGrant } from './installation-grants';
import { ConfigurationLifecycle, lifecycleActions } from './configuration-lifecycle';
import {InstallationInfrastructure,infrastructureGrant} from './installation-infrastructure';
import {RuntimeHistory,runtimeGrant} from './runtime-history';
import {billingGrant} from './billing-reconciliation';
import {CredentialReferences,credentialRead,credentialValidate} from './credential-references';
import { ProviderModels } from './provider-models';
import { InstallationFinance } from './installation-finance';
import { ConfigurationPlan, deploymentSettings } from './configuration-plan';
export { deploymentSettings } from './configuration-plan';

const EngineeringGenerations = deferredPanel(panels => panels.EngineeringGenerations);
const ProviderConfiguration = deferredPanel(panels => panels.ProviderConfiguration);
const EngineeringRouting = lazy(() => import('./engineering-routing').then(module => ({default: module.EngineeringRouting})));
const ProviderRegistration = deferredPanel(panels => panels.ProviderRegistration);

const FoundationalRules = deferredPanel(panels => panels.FoundationalRules);
const InstallationGovernance = deferredPanel(panels => panels.InstallationGovernance);

const InstallationQueue = deferredPanel(panels => panels.InstallationQueue);

const InstallationTrust = deferredPanel(panels => panels.InstallationTrust);
const InstallationIncidents = deferredPanel(panels => panels.InstallationIncidents);

const TeamWorkspaceCreation = deferredPanel(panels => panels.TeamWorkspaceCreation);

const auditGrant = 'installation.governance.read';
const financeManage = 'installation.finance.manage';
const financeGrant = 'installation.finance.read';
const planGrant = 'installation.configuration.plan';
const configurationGrant = 'installation.configuration.read';
const discoveryGrant='installation.providers.discover';
const providerGrant = 'installation.providers.read';
const observabilityGrant = 'installation.observability.read';
const lifecycleGrants = lifecycleActions.map(action => 'installation.configuration.'+action);
const installationOperations = new Set([
  infrastructureGrant, queueGrant, trustGrant, incidentGrant, teamWorkspaceGrant, runtimeGrant, billingGrant, credentialRead, credentialValidate,
  discoveryGrant, configurationGrant, observabilityGrant, providerGrant, providerConfigurationGrant, providerRegistrationRead, providerRegistrationManage, routingRead, routingManage, planGrant,
  financeGrant, financeManage, auditGrant, engineeringRead, ...lifecycleGrants, ...engineeringChanges,
]);
const invalid = () => new ApiError(0, 'Installation information could not be verified.');
const timestamp = (value: unknown): value is string => typeof value === 'string' && Number.isFinite(Date.parse(value));

function grantState(value: unknown, principal: string) {
  const session = record(value);
  if (!sameId(session.principal, principal) || session.identityKind !== 'user' || session.authorizationVersion !== 1 || session.workspace !== null)
    throw invalid();
  const grants = new Set<string>();
  const revisions=new Map<string,string>();
  for (const grant of rows(session.installationGrants)) {
    if (grant.scope !== 'installation' || !(digest(grant.revision) && grant.revision === grant.revision.toLowerCase()) || typeof grant.operation !== 'string') throw invalid();
    if (revisions.has(grant.operation)) throw invalid();
    revisions.set(grant.operation,grant.revision);
    if (installationOperations.has(grant.operation)) grants.add(grant.operation);
  }
  if (!grants.has(configurationGrant)) for (const operation of [planGrant,...lifecycleGrants]) grants.delete(operation);
  if (!grants.has(engineeringRead)) for (const change of engineeringChanges) grants.delete(change);
  if(!grants.has(observabilityGrant) || revisions.get(observabilityGrant)!==revisions.get(runtimeGrant))grants.delete(runtimeGrant);
  if(!grants.has(financeGrant) || revisions.get(financeGrant)!==revisions.get(billingGrant))grants.delete(billingGrant);
  if (!grants.has(financeGrant)) grants.delete(financeManage);
  if (!grants.has(providerRegistrationRead) || revisions.get(providerRegistrationRead) !== revisions.get(providerRegistrationManage))
    grants.delete(providerRegistrationManage);
  if (!grants.has(routingRead) || revisions.get(routingRead) !== revisions.get(routingManage)) grants.delete(routingManage);
  if(!grants.has(providerGrant) || revisions.get(providerGrant)!==revisions.get(credentialRead))grants.delete(credentialRead);
  if(!grants.has(credentialRead) || revisions.get(credentialRead)!==revisions.get(credentialValidate))grants.delete(credentialValidate);
  if(!grants.has(providerGrant))grants.delete(discoveryGrant);
  if (![providerGrant, engineeringRead].every(dependency => grants.has(dependency) &&
      revisions.get(dependency) === revisions.get(providerConfigurationGrant))) grants.delete(providerConfigurationGrant);
  return {grants,revisions};
}
export function installationGrants(value:unknown,principal:string) {
  return grantState(value,principal).grants;
}

type Session = { secret:string; principal:string | null; canReadIdentity:boolean; life:AbortController };
type Installation = { session:Session; grants:Set<string>; revisions:Map<string,string>; boundary:ReturnType<typeof createScope> };

export function useInstallation(session: Session | null) {
  const [current,setCurrent] = useState<Installation | null>(null);
  useEffect(() => {
    if (!session?.canReadIdentity || !uuid(session.principal)) return;
    const principal = session.principal;
    let check: AbortController | undefined;
    let boundary: ReturnType<typeof createScope> | undefined;
    const clear = () => {
      check?.abort();
      boundary?.dispose();
      setCurrent(null);
    };
    const recheck = () => {
      clear();
      if (document.hidden || session.life.signal.aborted) return;
      check = new AbortController();
      const signal = AbortSignal.any([session.life.signal, check.signal]);
      const read = scopedRequest(session.secret, signal, () => undefined);
      void read('/api/v1/session/capabilities', value => grantState(value,principal)).then(({grants,revisions}) => {
        if (signal.aborted || !grants.size) return;
        boundary = createScope(session.secret, '', clear, signal);
        const installScope = boundary.scope;
        installScope.verify = async () => {
          try {
            const fresh = await installScope.request('/api/v1/session/capabilities', value => grantState(value,principal));
            if (fresh.grants.size === grants.size && [...grants].every(grant => fresh.grants.has(grant) && fresh.revisions.get(grant)===revisions.get(grant))) return;
          } catch {
            // An unavailable authority check invalidates the grant for this session.
          }
          if (!installScope.signal.aborted) clear();
          throw new ApiError(403);
        };
        setCurrent({session, grants, revisions, boundary});
      }).catch(() => { /* Optional installation access stays closed after a failed check. */ });
    };
    recheck();
    window.addEventListener('focus', recheck);
    document.addEventListener('visibilitychange', recheck);
    const timer = setInterval(recheck,60_000);
    return () => {
      check?.abort();
      boundary?.dispose();
      window.removeEventListener('focus',recheck);
      document.removeEventListener('visibilitychange',recheck);
      clearInterval(timer);
    };
  }, [session]);
  return current?.session === session && !current.boundary.scope.signal.aborted ? current : null;
}

export function observedHealth(value: unknown) {
  const result = record(value);
  if (!timestamp(result.observedAtUtc) || typeof result.ready !== 'boolean') throw invalid();
  if (result.measurement === null) return { observedAtUtc:result.observedAtUtc, ready:result.ready, measurement:null };
  const sample = record(result.measurement);
  if (!timestamp(sample.observedAt) || !(sample.readyWorkers === null || version(sample.readyWorkers)) || !(sample.busyWorkers === null || version(sample.busyWorkers)) ||
      !(sample.residentBytes === null || version(sample.residentBytes)) ||
      !(sample.processCpuCores === null || (typeof sample.processCpuCores === 'number' && Number.isFinite(sample.processCpuCores) && sample.processCpuCores >= 0)) ||
      !(sample.databaseHealth === null || typeof sample.databaseHealth === 'string')) throw invalid();
  return { observedAtUtc:result.observedAtUtc, ready:result.ready, measurement:{
    observedAt:sample.observedAt, residentBytes:sample.residentBytes, processCpuCores:sample.processCpuCores,
    readyWorkers:sample.readyWorkers, busyWorkers:sample.busyWorkers, databaseHealth:sample.databaseHealth,
  } };
}

export function registeredProviders(value: unknown) {
  const seen = new Set<string>();
  return rows(record(value).providers).map(provider => {
    const { id, enabled, configuredModel, modelDiscovery, funding, location } = provider;
    if (typeof id !== 'string' || !id.trim() || seen.has(id) || typeof enabled !== 'boolean' ||
      !(configuredModel === null || typeof configuredModel === 'string' && configuredModel.trim()) ||
      !['Unknown','Unsupported','Unverified','Supported'].includes(String(modelDiscovery)) || typeof modelDiscovery !== 'string' ||
      !['Unknown','Subscription','PrepaidMonetaryCredit','MeteredMonetary','Local'].includes(String(funding)) || typeof funding !== 'string' ||
      !['Unspecified','InsideDeployment','OutsideDeployment'].includes(String(location)) || typeof location !== 'string') throw invalid();
    seen.add(id);
    if(provider.discoveryEnabled!==undefined && typeof provider.discoveryEnabled!=='boolean') throw invalid();
    return {id, enabled, configuredModel, modelDiscovery, funding, location,
      ...(provider.discoveryEnabled===undefined ? {} : {discoveryEnabled:provider.discoveryEnabled})};
  });
}

function Providers({discover}:{discover:boolean}) {
  const view = useRead('/api/v1/platform/providers', registeredProviders);
  if (withdrawn(view.error)) return null;
  return <Panel title="Registered providers"><Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <Table caption="Registered providers" data={view.data} columns={[
      {key:'id',title:'Provider'}, {key:'enabled',title:'Enabled at startup'}, {key:'configuredModel'}, {key:'modelDiscovery'}, {key:'funding'}, {key:'location'},
    ]}/>}
    {!view.error && discover && view.data?.filter(provider=>provider.discoveryEnabled).map(provider=>
      <ProviderModels key={provider.id} provider={provider.id}/>)}
  </Panel>;
}

function withdrawn(error: Error | null) { return error instanceof ApiError && [401,403,404].includes(error.status); }
function Health() {
  const view = useRead('/api/v1/platform/observability', observedHealth);
  if (withdrawn(view.error)) return null;
  return <Panel title="Installation health"><Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <><Facts data={{ready:view.data.ready, observedAtUtc:view.data.observedAtUtc}}/>
      {view.data.measurement ? <Facts data={view.data.measurement}/> : <p>No retained worker measurement.</p>}</>}
  </Panel>;
}
function Configuration({ grants, actor }: { grants:Set<string>; actor:string }) {
  const view = useRead('/api/v1/platform/configuration', deploymentSettings);
  if (withdrawn(view.error)) return null;
  return <Panel title="Installation startup configuration"><Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <>
      <Facts data={view.data} fields={['owner','revision','admissionEnabled','dispatchEnabled','publicationEnabled','restartRequired']}/>
      <h3>Disabled providers</h3>{view.data.disabledProviders.length ?
        <ul>{view.data.disabledProviders.map(provider => <li key={provider}>{provider}</li>)}</ul> : <p>No disabled providers.</p>}
      {grants.has(planGrant) && <ConfigurationPlan key={view.data.revision} current={view.data}/>}
      <ConfigurationLifecycle running={view.data} grants={grants} actor={actor}/>
    </>}
  </Panel>;
}
export function InstallationAdministration({ access }: { access:Installation }) {
  return <DataScope key={access.boundary.scope.generation} scope={access.boundary.scope}>
    {access.grants.has(engineeringRead) && <Suspense fallback={<Feedback pending/>}><EngineeringGenerations grants={access.grants} actor={access.session.principal!}/></Suspense>}
    {access.grants.has(infrastructureGrant) && <InstallationInfrastructure/>}
    {access.grants.has(runtimeGrant) && <RuntimeHistory/>}
    {access.grants.has(queueGrant) && <Suspense fallback={<Feedback pending/>}><InstallationQueue/></Suspense>}
    {access.grants.has(incidentGrant) && <Suspense fallback={<Feedback pending/>}><InstallationIncidents/></Suspense>}
    {access.grants.has(trustGrant) && <Suspense fallback={<Feedback pending/>}><InstallationTrust/></Suspense>}
    {access.grants.has(teamWorkspaceGrant) && <Suspense fallback={<Feedback pending/>}><TeamWorkspaceCreation
      grantRevision={access.revisions.get(teamWorkspaceGrant)!} principal={access.session.principal!}
      lifetime={access.session.life.signal}/></Suspense>}
    {access.grants.has(observabilityGrant) && <Health/>}
    {access.grants.has(auditGrant) && <Suspense fallback={<Feedback pending/>}><InstallationGovernance/><FoundationalRules/></Suspense>}
    {access.grants.has(financeGrant) && <InstallationFinance canManage={access.grants.has(financeManage)}/>}
    {access.grants.has(credentialRead) && <CredentialReferences validate={access.grants.has(credentialValidate)}/>}
    {access.grants.has(providerGrant) && <Providers discover={access.grants.has(discoveryGrant)}/>}
    {access.grants.has(routingRead) && <Suspense fallback={<Feedback pending/>}><EngineeringRouting
      manage={access.grants.has(routingManage)} actor={access.session.principal!}/></Suspense>}
    {access.grants.has(providerRegistrationRead) && <Suspense fallback={<Feedback pending/>}><ProviderRegistration
      manage={access.grants.has(providerRegistrationManage)} actor={access.session.principal!}/></Suspense>}
    {access.grants.has(providerConfigurationGrant) && <Suspense fallback={<Feedback pending/>}><ProviderConfiguration grants={access.grants} actor={access.session.principal!}/></Suspense>}
    {access.grants.has(configurationGrant) && <Configuration grants={access.grants} actor={access.session.principal!}/>}
  </DataScope>;
}
