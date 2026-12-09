import { ApiError, query, record, rows, sameId, uuid } from '../api';
import { useRead, useScope, useWorkspace } from '../session';
import { Facts, Feedback, Panel, Table } from '../ui';
import { keyColumns } from './data';

export function PersonalIncidents({ task, run }: { task: string; run: string }) {
  const { workspace } = useScope();
  const view = useRead(useWorkspace() + '/self/incidents' + query({ task, run }), raw => {
    const page = record(raw);
    const invalid = () => new ApiError(0, 'Personal incidents could not be verified.');
    if (!sameId(page.workspace, workspace) || !sameId(page.task, task) || !sameId(page.run, run) ||
        page.coverage !== 'retained-attributed-build-verification' ||
        page.suppression !== 'other-events-and-unattributed-incidents-excluded' ||
        typeof page.truncated !== 'boolean' || typeof page.watermark !== 'string' ||
        !Number.isFinite(Date.parse(page.watermark))) throw invalid();
    const incidents = rows(page.rows);
    if (incidents.length > 25) throw invalid();
    return { checkedAtUtc: page.watermark, truncated: page.truncated, incidents: incidents.map(item => {
      if (!uuid(item.job) || !uuid(item.evidence) || typeof item.observedAtUtc !== 'string' ||
          !Number.isFinite(Date.parse(item.observedAtUtc))) throw invalid();
      return { job: item.job, evidence: item.evidence, observedAtUtc: item.observedAtUtc };
    }) };
  });
  const page = view.error ? undefined : view.data;
  return <Panel title="Confirmed Build verification incidents">
    <Feedback error={view.error} pending={view.isPending}/>
    {page && <Facts data={{ checkedAtUtc: page.checkedAtUtc }}/>}
    {page?.truncated && <p>Earlier incidents may be outside the retained window.</p>}
    {page && (page.incidents.length
      ? <Table caption="Attributed verification failures" data={page.incidents} columns={keyColumns('job','evidence','observedAtUtc')}/>
      : <p>No attributable verification failure was found in the retained window.</p>)}
  </Panel>;
}
