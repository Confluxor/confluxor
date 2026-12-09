import { ApiError, record } from '../api';
import { useRead } from '../session';
import { Facts, Feedback, Panel } from '../ui';

export const trustGrant = 'installation.trust.read';

const invalid = () => new ApiError(0, 'Installation trust evidence could not be verified.');
function requirement(value: unknown): keyof typeof requirementLabels {
  if (value === 'Classical' || value === 'PostQuantumRequired' || value === 'HybridRequired') return value;
  throw invalid();
}
function count(value: unknown) {
  if (typeof value !== 'string' || !/^(0|[1-9][0-9]{0,18})$/.test(value) ||
      (value.length === 19 && value > '9223372036854775807')) throw invalid();
  return value;
}
function observedAt(value: unknown) {
  if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|\+00:00)$/.test(value) ||
      !Number.isFinite(Date.parse(value))) throw invalid();
  return value;
}

export function trustPage(value: unknown) {
  const page = record(value);
  const policy = record(page.policy);
  const transport = record(page.transport);
  const access = record(page.access);
  if (page.version !== 1 || policy.version !== 1 || transport.policyAssessment !== 'MeetsPolicy' ||
      page.requestTokenSignatureAssessment !== 'MeetsPolicy') throw invalid();
  const transportRequirement = requirement(policy.transportRequirement);
  const signatureRequirement = requirement(policy.signatureRequirement);
  const { source, keyEstablishmentEvidence, workerTlsVersion } = transport;
  if (workerTlsVersion !== null && workerTlsVersion !== 'TLS 1.2' && workerTlsVersion !== 'TLS 1.3') throw invalid();
  if (source !== 'worker-listener' && source !== 'authenticated-ingress' && source !== 'unavailable') throw invalid();
  if (keyEstablishmentEvidence !== 'VerifiedClassical' && keyEstablishmentEvidence !== 'VerifiedHybrid' &&
      keyEstablishmentEvidence !== null) throw invalid();
  if ((source === 'worker-listener' && (keyEstablishmentEvidence !== 'VerifiedClassical' || workerTlsVersion === null)) ||
      (source === 'authenticated-ingress' && (keyEstablishmentEvidence !== 'VerifiedHybrid' || workerTlsVersion === 'TLS 1.2')) ||
      (source === 'unavailable' && (keyEstablishmentEvidence !== null || workerTlsVersion !== null)) ||
      (transportRequirement !== 'Classical' && keyEstablishmentEvidence === 'VerifiedClassical')) throw invalid();

  const { state, observedAtUtc, http401, http403 } = access;
  if (state !== 'unavailable' && state !== 'awaiting-sample' && state !== 'current' && state !== 'stale') throw invalid();
  if ((state === 'unavailable' || state === 'awaiting-sample') &&
      (observedAtUtc !== null || http401 !== null || http403 !== null)) throw invalid();
  return {
    policy: { version: policy.version, transportRequirement, signatureRequirement },
    transport: { source, keyEstablishmentEvidence, workerTlsVersion },
    access: state === 'current' || state === 'stale'
      ? { state, observedAtUtc: observedAt(observedAtUtc), http401: count(http401), http403: count(http403) }
      : { state, observedAtUtc: null, http401: null, http403: null },
  } as const;
}

const requirementLabels = { Classical: 'Classical', HybridRequired: 'Hybrid required', PostQuantumRequired: 'Post-quantum required' };
const evidenceLabels = { VerifiedClassical: 'Verified classical', VerifiedHybrid: 'Verified hybrid' };
const sourceLabels = { 'worker-listener': 'Worker listener', 'authenticated-ingress': 'Authenticated ingress evidence', unavailable: 'Unavailable' };

export function InstallationTrust() {
  const view = useRead('/api/v1/platform/trust', trustPage);
  const page = view.error ? undefined : view.data;
  return <Panel title="Installation trust" actions={<button type="button" disabled={view.isFetching}
    onClick={() => void view.refetch()}>Refresh trust evidence</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {page && <>
      <h3>Installed identity policy</h3>
      <Facts data={{ policyVersion: page.policy.version,
        transportRequirement: requirementLabels[page.policy.transportRequirement],
        tokenSignatureRequirement: requirementLabels[page.policy.signatureRequirement] }}/>
      <h3>This request</h3>
      <Facts data={{ transportEvidenceSource: sourceLabels[page.transport.source],
        keyEstablishmentEvidence: page.transport.keyEstablishmentEvidence === null ? null : evidenceLabels[page.transport.keyEstablishmentEvidence],
        workerTlsVersion: page.transport.workerTlsVersion, tokenSignatureAssessment: 'Meets policy' }}/>
      <h3>Retained management HTTP responses</h3>
      {page.access.state === 'unavailable' && <p>Runtime sampling is unavailable for this installation.</p>}
      {page.access.state === 'awaiting-sample' && <p>Waiting for the first retained access sample.</p>}
      {page.access.observedAtUtc !== null && <>
        <p>Totals since this Worker started, limited to responses observed after the management handler. Sample {page.access.state}.</p>
        <Facts data={{ observedAt: page.access.observedAtUtc, 'HTTP 401': page.access.http401, 'HTTP 403': page.access.http403 }}/>
      </>}
    </>}
  </Panel>;
}
