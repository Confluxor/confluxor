import { useState } from 'react';
import { utcTimestamp, ApiError, query, record, rows, sameId, uuid, workspacePath } from '../api';
import { downloadGovernancePage } from './governance-download';
import { useRead, useScope } from '../session';
import { Feedback, Panel, Table } from '../ui';

const rules = new Set('EngineeringAdmission EngineeringContinuation DraftReview DraftApproval DraftPublication DraftReconciliation Cancellation WorkspaceAuthorization GuardrailEligibility DeploymentControls SourceAuthority MembershipAuthority FinancialAuthority DispatchAuthority ClarificationAuthority RouteScope ManagedTool OperationalMonitoring OutcomeReporting PrerequisiteAuthority DeliveryAuthority EngineeringDisclosure'.split(' '));
const outcomes = new Set('Allowed Denied Conflict Unconfirmed Resolved Changed Replayed Unavailable'.split(' '));
const invalid = () => new ApiError(0,'The returned governance evidence does not match this request.');

export function personalEvidence(raw:unknown, workspace:string, task:string, run:string, after:string|undefined) {
  const page = record(raw);
  if (!sameId(page.workspace,workspace) || !sameId(page.task,task) || !sameId(page.run,run) ||
      page.coverage !== 'operational-window-personal-run-decisions' || page.suppression !== 'unattributed-and-other-recipients-excluded' ||
      !utcTimestamp(page.watermark)) throw invalid();
  let prior = after?.toLowerCase() ?? '';
  const entries = rows(page.rows).map(({request,rule,outcome,observedAtUtc}) => {
    if (!uuid(request) || request.toLowerCase() <= prior || typeof rule !== 'string' || !rules.has(rule) ||
        typeof outcome !== 'string' || !outcomes.has(outcome) || !utcTimestamp(observedAtUtc)) throw invalid();
    prior = request.toLowerCase();
    return {request,rule,outcome,observedAtUtc};
  });
  const next = page.nextAfter;
  if (entries.length > 25 || !(next === null || entries.length === 25 && uuid(next) && sameId(next,prior))) throw invalid();
  return {entries,next,watermark:page.watermark};
}

export function PersonalGovernance({task,run}:{task:string;run:string}) {
  const {workspace} = useScope();
  const [after,setAfter] = useState<string>();
  const path = workspacePath(workspace) + '/self/governance' + query({task,run,after,limit:25});
  const result = useRead(path, raw => personalEvidence(raw,workspace,task,run,after), {poll:60_000});
  const page = result.error ? undefined : result.data;
  return <Panel title="Personal governance evidence" actions={<button type="button" onClick={() => void result.refetch()}>Refresh personal evidence</button>}>
    <Feedback error={result.error} pending={result.isPending}/>
    {page && <>
      <p>This page shows the latest decision per request attributed to you in the current operational window, as of {page.watermark}. Archived decisions require separate access. Decisions for other recipients and unattributed events are excluded.</p>
      {page.entries.length ? <Table caption="Personal decisions for this run" data={page.entries}
        columns={[{key:'request',title:'Request ID'},{key:'rule'},{key:'outcome'},{key:'observedAtUtc',title:'Observed at (UTC)'}]}/> :
        <p>No matching decisions remain in the operational window on this page.</p>}
      <button type="button" disabled={result.isFetching} onClick={() => downloadGovernancePage('run-governance.json', {
        workspace,task,run,rows:page.entries,coverage:'operational-window-personal-run-decisions',
        suppression:'unattributed-and-other-recipients-excluded',watermark:page.watermark,nextAfter:page.next,
      })}>Download decisions JSON</button>
      <button type="button" disabled={!after} onClick={() => setAfter(undefined)}>First decisions</button>
      <button type="button" disabled={!page.next} onClick={() => { if (page.next) setAfter(page.next); }}>Next decisions</button>
    </>}
  </Panel>;
}
