import { useEffect, useState } from 'react';
import { ApiError, digest, record, rows, sameId, scopedRequest, uuid } from '../api';
import { createScope } from '../session';
import { qualityGrant, driftGrant, telemetryProfileRead, telemetryProfileManage, allocationRead, allocationManage, recoveryGrant, deliveryGrant, exceptionsGrant, executionRead, executionManage, routingRead, routingManage, engineeringRead, engineeringChanges, providerConfigurationGrant, queueGrant, trustGrant, teamWorkspaceGrant, incidentGrant, providerRegistrationRead, providerRegistrationManage, providerSignInRead, providerSignInManage, lifecycleActions, credentialRead, credentialValidate, credentialVerifyCustody, runtimeGrant, infrastructureGrant, billingGrant, auditGrant, financeManage, financeGrant, planGrant, configurationGrant, discoveryGrant, providerGrant, observabilityGrant } from './installation-grants';

const lifecycleGrants = lifecycleActions.map(action => 'installation.configuration.'+action);
const installationOperations = new Set([
  telemetryProfileRead, telemetryProfileManage, allocationRead, allocationManage,
  recoveryGrant, qualityGrant, driftGrant, deliveryGrant, exceptionsGrant, infrastructureGrant, queueGrant, trustGrant, incidentGrant, teamWorkspaceGrant, runtimeGrant, billingGrant, credentialRead, credentialValidate, credentialVerifyCustody,
  discoveryGrant, configurationGrant, observabilityGrant, providerGrant, providerConfigurationGrant, providerRegistrationRead, providerRegistrationManage, providerSignInRead, providerSignInManage, routingRead, routingManage, executionRead, executionManage, planGrant,
  financeGrant, financeManage, auditGrant, engineeringRead, ...lifecycleGrants, ...engineeringChanges,
]);
const invalid = () => new ApiError(0, 'Installation information could not be verified.');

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
  for (const [read, dependent] of [
    [observabilityGrant,runtimeGrant], [financeGrant,billingGrant], [routingRead,routingManage],
    [executionRead,executionManage], [telemetryProfileRead,telemetryProfileManage], [allocationRead,allocationManage], [providerRegistrationRead,providerRegistrationManage], [providerSignInRead,providerSignInManage],
    [providerGrant,discoveryGrant], [providerGrant,credentialRead], [credentialRead,credentialValidate], [credentialRead,credentialVerifyCustody],
  ] as const)
    if (!grants.has(read) || revisions.get(read) !== revisions.get(dependent)) grants.delete(dependent);
  if (!grants.has(financeGrant)) grants.delete(financeManage);
  if (![providerGrant, engineeringRead].every(dependency => grants.has(dependency) &&
      revisions.get(dependency) === revisions.get(providerConfigurationGrant))) grants.delete(providerConfigurationGrant);
  return {grants,revisions};
}
export function installationGrants(value:unknown,principal:string) {
  return grantState(value,principal).grants;
}

type Session = { secret:string; principal:string | null; canReadIdentity:boolean; life:AbortController };
export type Installation = { session:Session; grants:Set<string>; revisions:Map<string,string>; boundary:ReturnType<typeof createScope> };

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
