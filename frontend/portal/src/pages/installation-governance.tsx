import { ApiError, digest, record, rows, uuid } from '../api';
import { useRead } from '../session';
import { Feedback, Panel, Table } from '../ui';

const code = (value:unknown):value is string => typeof value === 'string' && /^[A-Za-z][A-Za-z0-9]{0,95}$/.test(value);
const invalid = () => new ApiError(0,'Retained installation decisions could not be verified.');
export function auditEvidence(value:unknown) {
  const page = record(value);
  const decisions = rows(page.decisions);
  if (page.source !== 'retained-operational-events' || typeof page.hasMore !== 'boolean' || decisions.length > 100 ||
      page.hasMore && decisions.length !== 100) throw invalid();
  const entries = decisions.map(entry => {
    const {request,rule,outcome,observedAtUtc,policyDigest,artifactDigest} = entry;
    if (!uuid(request) || !code(rule) || !code(outcome) || typeof observedAtUtc !== 'string' ||
        !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(observedAtUtc) || !Number.isFinite(Date.parse(observedAtUtc)) ||
        !(policyDigest === null || digest(policyDigest)) || !(artifactDigest === null || digest(artifactDigest))) throw invalid();
    return {request,rule,outcome,observedAtUtc,policyDigest,artifactDigest};
  });
  return {entries,hasMore:page.hasMore};
}

export function InstallationGovernance() {
  const view = useRead('/api/v1/platform/governance', auditEvidence);
  if (view.error instanceof ApiError && [401,403,404].includes(view.error.status)) return null;
  const data = view.error ? undefined : view.data;
  return <Panel title="Recent installation governance decisions" actions={<button type="button" onClick={() => void view.refetch()}>Refresh decisions</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {data && <>
      <p>This view shows up to 100 recent installation decisions from retained operational events.</p>
      {data.entries.length ? <Table caption="Retained installation decisions" data={data.entries} columns={[
        {key:'request',title:'Request ID'}, {key:'rule'}, {key:'outcome'}, {key:'observedAtUtc',title:'Observed at (UTC)'},
        {key:'policyDigest'}, {key:'artifactDigest'},
      ]}/> : <p>No retained installation decisions were returned.</p>}
      {data.hasMore && <p>Earlier retained decisions exist beyond the latest 100.</p>}
    </>}
  </Panel>;
}
