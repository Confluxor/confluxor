import { ApiError, record } from '../api';
import { useRead } from '../session';
import { Facts, Feedback, Panel } from '../ui';

export { incidentGrant } from './installation-grants';

const labels = {
  current: 'Current evaluations',
  unavailable: 'Installation incident monitoring is unavailable.',
  'awaiting-evaluation': 'Waiting for current evaluations of all configured installation rules.',
  stale: 'Installation incident evaluations are stale.',
  'insufficient-evidence': 'The incident engine recorded insufficient evidence.',
  'capacity-exceeded': 'The configured rules exceed the observation limit.',
} as const;

function invalid() {
  return new ApiError(0, 'Installation incident evidence could not be verified.');
}

function utc(value: unknown) {
  if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|\+00:00)$/.test(value) ||
      !Number.isFinite(Date.parse(value))) throw invalid();
  return value;
}

export function incidentObservation(input: unknown) {
  const page = record(input);
  const { coverage, suppression, series, evidenceLinks } = page;
  if (page.version !== 1 || page.scope !== 'installation' || page.unit !== 'incidents' ||
      typeof coverage !== 'string' || !Object.hasOwn(labels, coverage) ||
      !Array.isArray(series) || series.length !== 1 || !Array.isArray(evidenceLinks) || evidenceLinks.length !== 0)
    throw invalid();
  const { name, value } = record(series[0]);
  if (name !== 'active-incidents' || (coverage === 'current'
    ? suppression !== 'none' || typeof value !== 'number' || !Number.isInteger(value) || value < 0 || value > 32
    : suppression !== 'withheld' || value !== null)) throw invalid();
  const from = utc(page.fromUtc);
  const until = utc(page.untilUtc);
  const asOf = utc(page.asOfUtc);
  if (Date.parse(until) !== Date.parse(asOf) || Date.parse(until) - Date.parse(from) !== 120_000) throw invalid();
  return { coverage: coverage as keyof typeof labels, asOf, active: typeof value === 'number' ? value : null };
}

export function InstallationIncidents() {
  const view = useRead('/api/v1/platform/observability/incidents', incidentObservation);
  const observation = view.error ? undefined : view.data;
  return <Panel title="Installation incidents" actions={<button type="button" disabled={view.isFetching}
    onClick={() => void view.refetch()}>Refresh incidents</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {observation && <>
      <p>{labels[observation.coverage]}</p>
      <Facts data={{ evaluatedAsOf: observation.asOf, activeIncidents: observation.active }}/>
    </>}
  </Panel>;
}
