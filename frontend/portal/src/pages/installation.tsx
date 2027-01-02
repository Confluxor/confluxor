import { Fragment } from 'react';
import { accessDenied, ApiError, record, rows, version } from '../api';
import { DataScope, useRead } from '../session';
import { Facts, Feedback, Panel, Table } from '../ui';
import { qualityGrant, driftGrant, telemetryProfileRead, telemetryProfileManage, allocationRead, allocationManage, recoveryGrant, deliveryGrant, exceptionsGrant, executionRead, executionManage, routingRead, routingManage, engineeringRead, providerConfigurationGrant, queueGrant, trustGrant, teamWorkspaceGrant, incidentGrant, providerRegistrationRead, providerRegistrationManage, providerSignInRead, providerSignInManage, credentialRead, credentialValidate, credentialVerifyCustody, runtimeGrant, infrastructureGrant, auditGrant, financeManage, financeGrant, planGrant, configurationGrant, discoveryGrant, providerGrant, observabilityGrant } from './installation-grants';
import { InstallationTelemetryProfiles } from './telemetry-profiles';
import { InstallationFundingAllocations } from './funding-allocations';
import type { Installation } from './installation-access';
export { useInstallation, installationGrants } from './installation-access';
import { ConfigurationLifecycle } from './configuration-lifecycle';
import { InstallationMaintenance } from './installation-maintenance';
import {InstallationInfrastructure} from './installation-infrastructure';
import {RuntimeHistory} from './runtime-history';
import {CredentialReferences} from './credential-references';
import { ProviderModels } from './provider-models';
import { ProviderModelQualification } from './provider-model-qualification';
import { InstallationFinance } from './installation-finance';
import { ConfigurationPlan, deploymentSettings } from './configuration-plan';
export { deploymentSettings } from './configuration-plan';

import { EngineeringGenerations } from './engineering-generations';
import { ProviderConfiguration } from './provider-configuration';
import { FoundationalRules, InstallationGovernance } from './installation-governance';
import { InstallationQueue } from './installation-queue';
import { InstallationTrust } from './installation-trust';
import { TeamWorkspaceCreation } from './team-workspace-creation';
import { InstallationIncidents } from './installation-incidents';
import { EngineeringRouting } from './engineering-routing';
import { RecoveryReceiptLookup } from './recovery-receipt';
import { InstallationQuality, InstallationDrift } from './installation-evaluation';
import { InstallationDeliveries, InstallationExceptionEligibility } from './installation-purpose-observations';
import { ProviderRegistration } from './provider-registration';
import { ProviderSignIn } from './provider-sign-in';

const invalid = () => new ApiError(0, 'Installation information could not be verified.');
const timestamp = (value: unknown): value is string => typeof value === 'string' && Number.isFinite(Date.parse(value));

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
    if(provider.discoveryEnabled!==undefined && typeof provider.discoveryEnabled!=='boolean' ||
      provider.discoveryReceiptVersion!==undefined && (provider.discoveryReceiptVersion!==1 || provider.discoveryEnabled!==true) ||
      provider.modelQualificationAvailable!==undefined && (provider.modelQualificationAvailable!==true || typeof configuredModel!=='string')) throw invalid();
    return {id, enabled, configuredModel, modelDiscovery, funding, location,
      ...(provider.discoveryEnabled===undefined ? {} : {discoveryEnabled:provider.discoveryEnabled}),
      ...(provider.discoveryReceiptVersion===1 ? {discoveryReceiptVersion:1 as const} : {}),
      ...(provider.modelQualificationAvailable===true ? {modelQualificationAvailable:true as const} : {})};
  });
}

function Providers({discover}:{discover:boolean}) {
  const view = useRead('/api/v1/platform/providers', registeredProviders);
  if (accessDenied(view.error)) return null;
  return <Panel title="Registered providers"><Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <Table caption="Registered providers" data={view.data} columns={[
      {key:'id',title:'Provider'}, {key:'enabled',title:'Enabled at startup'}, {key:'configuredModel'}, {key:'modelDiscovery'}, {key:'funding'}, {key:'location'},
    ]}/>}
    {!view.error && view.data?.map(provider=>
      <Fragment key={provider.id}>
        {discover && provider.discoveryEnabled &&
          <ProviderModels key={provider.discoveryReceiptVersion} provider={provider.id} receiptVersion={provider.discoveryReceiptVersion}/>}
        {provider.modelQualificationAvailable && provider.configuredModel &&
          <ProviderModelQualification key={provider.configuredModel} provider={provider.id} model={provider.configuredModel}/>}
      </Fragment>)}
  </Panel>;
}

function Health() {
  const view = useRead('/api/v1/platform/observability', observedHealth);
  if (accessDenied(view.error)) return null;
  return <Panel title="Installation health"><Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <><Facts data={{ready:view.data.ready, observedAtUtc:view.data.observedAtUtc}}/>
      {view.data.measurement ? <Facts data={view.data.measurement}/> : <p>No retained worker measurement.</p>}</>}
  </Panel>;
}
function Configuration({ grants, actor }: { grants:Set<string>; actor:string }) {
  const view = useRead('/api/v1/platform/configuration', deploymentSettings);
  if (accessDenied(view.error)) return null;
  return <Panel title="Installation startup configuration"><Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <>
      <Facts data={view.data} fields={['owner','revision','admissionEnabled','dispatchEnabled','publicationEnabled','restartRequired']}/>
      <h3>Disabled providers</h3>{view.data.disabledProviders.length ?
        <ul>{view.data.disabledProviders.map(provider => <li key={provider}>{provider}</li>)}</ul> : <p>No disabled providers.</p>}
      {grants.has(planGrant) && <ConfigurationPlan key={view.data.revision} current={view.data}/>}
      <ConfigurationLifecycle running={view.data} grants={grants} actor={actor}/>
      <InstallationMaintenance running={view.data} grants={grants}/>
    </>}
  </Panel>;
}
const installationPanels = [
  [infrastructureGrant, InstallationInfrastructure], [runtimeGrant, RuntimeHistory],
  [queueGrant, InstallationQueue], [recoveryGrant, RecoveryReceiptLookup], [deliveryGrant, InstallationDeliveries], [qualityGrant, InstallationQuality], [driftGrant, InstallationDrift],
  [exceptionsGrant, InstallationExceptionEligibility], [incidentGrant, InstallationIncidents], [trustGrant, InstallationTrust],
] as const;
export function InstallationAdministration({ access }: { access:Installation }) {
  return <DataScope key={access.boundary.scope.generation} scope={access.boundary.scope}>
    {access.grants.has(engineeringRead) && <EngineeringGenerations grants={access.grants} actor={access.session.principal!}/>}
    {installationPanels.map(([grant, View]) => access.grants.has(grant) && <View key={grant}/>)}
    {access.grants.has(telemetryProfileRead) && <InstallationTelemetryProfiles
      manage={access.grants.has(telemetryProfileManage)} actor={access.session.principal!}/>}
    {access.grants.has(teamWorkspaceGrant) && <TeamWorkspaceCreation
      grantRevision={access.revisions.get(teamWorkspaceGrant)!} principal={access.session.principal!}
      lifetime={access.session.life.signal}/>}
    {access.grants.has(observabilityGrant) && <Health/>}
    {access.grants.has(auditGrant) && <><InstallationGovernance/><FoundationalRules/></>}
    {access.grants.has(allocationRead) && <InstallationFundingAllocations
      manage={access.grants.has(allocationManage)} actor={access.session.principal!}/>}
    {access.grants.has(financeGrant) && <InstallationFinance canManage={access.grants.has(financeManage)}/>}
    {access.grants.has(credentialRead) && <CredentialReferences validate={access.grants.has(credentialValidate)}
      verifyCustody={access.grants.has(credentialVerifyCustody)}/>}
    {access.grants.has(providerSignInRead) && <ProviderSignIn manage={access.grants.has(providerSignInManage)}/>}
    {access.grants.has(providerGrant) && <Providers discover={access.grants.has(discoveryGrant)}/>}
    {([ [executionRead, executionManage], [routingRead, routingManage] ] as const).map(([read, manage]) =>
      access.grants.has(read) && <EngineeringRouting key={read} execution={read === executionRead}
        manage={access.grants.has(manage)} actor={access.session.principal!}/>)}
    {access.grants.has(providerRegistrationRead) && <ProviderRegistration
      manage={access.grants.has(providerRegistrationManage)} actor={access.session.principal!}/>}
    {access.grants.has(providerConfigurationGrant) && <ProviderConfiguration grants={access.grants} actor={access.session.principal!}/>}
    {access.grants.has(configurationGrant) && <Configuration grants={access.grants} actor={access.session.principal!}/>}
  </DataScope>;
}
