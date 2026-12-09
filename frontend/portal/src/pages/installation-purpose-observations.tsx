import { ApiError, record, version, type Row } from '../api';
import { useRead } from '../session';
import { Facts, Feedback, Panel } from '../ui';

const invalid = () => new ApiError(0, 'Installation evidence could not be verified.');

export function InstallationDeliveries() {
  const view = useRead('/api/v1/platform/observability/deliveries', (raw): Row => {
    const { version: schema, scope, coverage, suppression, asOfUtc, expiredUndelivered, retainedPending } = record(raw);
    if (schema !== 1 || scope !== 'installation') throw invalid();
    if (coverage === 'durable-consumer' && suppression === 'none' && version(expiredUndelivered) &&
        typeof retainedPending === 'boolean' && typeof asOfUtc === 'string' && Number.isFinite(Date.parse(asOfUtc)))
      return { coverage, asOfUtc, expiredUndelivered, retainedPending };
    if (typeof coverage === 'string' && ['unavailable', 'not-eligible', 'awaiting-consumer'].includes(coverage) && suppression === 'withheld' &&
        asOfUtc === null && expiredUndelivered === null && retainedPending === null) return { coverage };
    throw invalid();
  });
  return <Panel title="Installation telemetry delivery">
    <Feedback pending={view.isPending} error={view.error}/>
    {!view.error && view.data && <Facts data={view.data}/>}
  </Panel>;
}

export function InstallationExceptionEligibility() {
  const view = useRead('/api/v1/platform/governance/exceptions', raw => {
    const { version: schema, scope, registry, eligibleOperations } = record(raw);
    if (schema !== 1 || scope !== 'installation' || (registry !== 'stock' && registry !== 'pinned-stock') ||
        !version(eligibleOperations) || eligibleOperations > 128 || registry === 'stock' && eligibleOperations !== 0) throw invalid();
    return { registry, eligibleOperations };
  });
  return <Panel title="Installation exception eligibility">
    <Feedback pending={view.isPending} error={view.error}/>
    {!view.error && view.data && <Facts data={view.data}/>}
  </Panel>;
}
