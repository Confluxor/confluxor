import { ApiError, query, record, rows, sameId, text, uuid, workspacePath } from '../api';
import { useRead, useScope } from '../session';
import { Feedback, Panel, Table } from '../ui';

const outcomes = new Set(('Succeeded Cancelled TimedOut StartFailed AuthenticationUnavailable ProcessFailed AgentFailed InvalidOutput ' +
  'PolicyUnavailable UnsupportedExecutionMode RateLimited InvalidProviderRequest ProviderUnavailable UnsupportedModel ContextOverflow ' +
  'PartialOutput UnknownProviderOutcome FundingUnavailable').split(' '));
const utc = (value: unknown): value is string => typeof value === 'string' &&
  /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(value) && Number.isFinite(Date.parse(value));
const identifier = (value: unknown): value is string | null =>
  value === null || typeof value === 'string' && /^[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}$/.test(value);
const invalid = () => new ApiError(0, 'The provider evidence could not be verified for this run.');

export function providerEvidence(raw: unknown, workspace: string, task: string, run: string) {
  const page = record(raw);
  if (!sameId(page.workspace, workspace) || !sameId(page.task, task) || !sameId(page.run, run) ||
      !utc(page.watermark) || page.nextAfter !== null || page.coverage !== 'operational-window-personal-run-provider-evidence' ||
      page.suppression !== 'unattributed-and-other-recipients-excluded') throw invalid();
  let previous = '';
  const dispatches = new Set<string>();
  const entries = rows(page.rows).map(({ job, dispatch, provider, model, modelRevision, providerOutcome, observedAtUtc }) => {
    if (!uuid(job) || job.toLowerCase() <= previous || !uuid(dispatch) || dispatches.has(dispatch.toLowerCase()) ||
        !identifier(provider) || !identifier(model) || !identifier(modelRevision) || !utc(observedAtUtc) ||
        (providerOutcome !== null && (typeof providerOutcome !== 'string' || !outcomes.has(providerOutcome))) ||
        (model === null) !== (modelRevision === null) ||
        (model !== null && provider === null) || (provider !== null && providerOutcome === null)) throw invalid();
    previous = job.toLowerCase();
    dispatches.add(dispatch.toLowerCase());
    return { job, dispatch, provider, model, modelRevision, providerOutcome, observedAtUtc };
  });
  if (entries.length > 65) throw invalid();
  return { entries, watermark: page.watermark };
}

export function PersonalProviderEvidence({ task, run }: { task: string; run: string }) {
  const { workspace } = useScope();
  const path = workspacePath(workspace) + '/self/provider-evidence' + query({ task, run });
  const result = useRead(path, raw => providerEvidence(raw, workspace, task, run), { poll: 60_000 });
  const page = result.error ? undefined : result.data;
  return <Panel title="Provider evidence for this run"
    actions={<button type="button" onClick={() => void result.refetch()}>Refresh provider evidence</button>}>
    <Feedback error={result.error} pending={result.isPending}/>
    {page && <>
      <p>Attributed dispatch evidence retained as of {page.watermark}. Qualified model refers to the route recorded at dispatch.</p>
      {page.entries.length ? <Table caption="Personal provider evidence" data={page.entries} columns={[
        { key: 'job' }, { key: 'dispatch' }, { key: 'provider', render: row => text(row.provider) || 'Unknown' },
        { key: 'model', title: 'Qualified model', render: row => text(row.model) || 'Unknown' },
        { key: 'modelRevision', title: 'Model revision', render: row => text(row.modelRevision) || 'Unknown' },
        { key: 'providerOutcome', title: 'Provider outcome', render: row => text(row.providerOutcome) || 'Unknown' },
        { key: 'observedAtUtc', title: 'Observed at (UTC)' },
      ]}/> : <p>No attributable provider dispatch evidence is retained for this run.</p>}
    </>}
  </Panel>;
}
