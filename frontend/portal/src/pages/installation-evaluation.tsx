import { ApiError, record, rows, version } from '../api';
import { useRead } from '../session';
import { Panel, Feedback, Facts, Table } from '../ui';
import { keyColumns } from './data';

const driftStates = ['NormalVariation', 'PossibleDrift', 'ConfirmedDrift'];
const qualityMetrics = ['VerificationPassRate', 'FirstPassRate'];
const driftMetrics = [...qualityMetrics, 'MeanCostUsd', 'MeanOutputTokens', 'MeanLatencyMs', 'OutputTokensPerSecond',
  'RoutingShare', 'ContextBudgetBytes', 'ProviderFailureRate'];
const date = (value: unknown): value is string => typeof value === 'string' && Number.isFinite(Date.parse(value));

export function evaluationPage(raw: unknown, view: 'quality' | 'drift') {
  const { version: schema, scope, view: actual, asOfUtc, coverage, series } = record(raw);
  const invalid = () => new ApiError(0, 'Installation cohort evidence could not be verified.');
  if (schema !== 1 || scope !== 'installation-purpose' || actual !== view || !date(asOfUtc)) throw invalid();
  const drift = view === 'drift';
  const points = rows(series).map(({ metric, coverage: state, evaluatedAtUtc, value, samples, classification }) => {
    if (typeof metric !== 'string' || !(drift ? driftMetrics : qualityMetrics).includes(metric) || typeof state !== 'string') throw invalid();
    if (state === 'current') {
      if (!date(evaluatedAtUtc) || Date.parse(evaluatedAtUtc) > Date.parse(asOfUtc) || !version(samples) || samples < 5 ||
          (drift ? value !== null || typeof classification !== 'string' || !driftStates.includes(classification)
            : classification !== null || typeof value !== 'number' || value < 0 || value > 1)) throw invalid();
    } else if (!['awaiting-evaluation', 'stale', 'insufficient-evidence'].includes(state) ||
      evaluatedAtUtc !== null || value !== null || samples !== null || classification !== null) throw invalid();
    return { metric, coverage: state, evaluatedAtUtc, result: (drift ? classification : value) ?? null, samples };
  });
  if (points.length > 16 || new Set(points.map(point => point.metric)).size !== points.length ||
      coverage !== (points.length ? 'enrolled' : 'withheld')) throw invalid();
  return { coverage, asOfUtc, points };
}

function Evaluation({ view }: { view: 'quality' | 'drift' }) {
  const read = useRead('/api/v1/platform/observability/' + view, raw => evaluationPage(raw, view));
  const data = !read.error && read.data;
  return <Panel title={view === 'quality' ? 'Installation cohort quality' : 'Installation cohort drift'}>
    <Feedback pending={read.isPending} error={read.error}/>
    {data && <>
      <Facts data={{ coverage: data.coverage, asOfUtc: data.asOfUtc }}/>
      {data.points.length > 0 && <Table caption="Enrolled operations cohort" data={data.points}
        columns={keyColumns('metric', 'coverage', 'result', 'samples', 'evaluatedAtUtc')}/>}
    </>}
  </Panel>;
}

export function InstallationQuality() { return <Evaluation view="quality"/>; }
export function InstallationDrift() { return <Evaluation view="drift"/>; }
