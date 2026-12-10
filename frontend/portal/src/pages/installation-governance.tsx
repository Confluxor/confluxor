import { useState } from 'react';
import { accessDenied, utcTimestamp, ApiError, digest, record, rows, uuid } from '../api';
import { downloadGovernancePage } from './governance-download';
import { useRead } from '../session';
import { Feedback, Panel, Table } from '../ui';

const code = (value:unknown):value is string => typeof value === 'string' && /^[A-Za-z][A-Za-z0-9]{0,95}$/.test(value);
const invalid = () => new ApiError(0,'Retained installation decisions could not be verified.');
export function auditEvidence(value:unknown, before?:string) {
  const page = record(value);
  const decisions = rows(page.decisions);
  if (page.source !== 'retained-operational-events' || typeof page.hasMore !== 'boolean' || decisions.length > 100 ||
      page.hasMore && decisions.length !== 100) throw invalid();
  const entries = decisions.map(entry => {
    const {request,rule,outcome,observedAtUtc,policyDigest,artifactDigest} = entry;
    if (!uuid(request) || !code(rule) || !code(outcome) || !utcTimestamp(observedAtUtc) ||
        !(policyDigest === null || digest(policyDigest)) || !(artifactDigest === null || digest(artifactDigest))) throw invalid();
    return {request,rule,outcome,observedAtUtc,policyDigest,artifactDigest};
  });
  const next = page.nextBefore;
  if (next !== undefined && (!page.hasMore || typeof next !== 'string' || !/^[1-9][0-9]{0,18}$/.test(next) ||
      BigInt(next) > 9223372036854775807n || before && BigInt(next) >= BigInt(before))) throw invalid();
  return {entries,hasMore:page.hasMore,...(next === undefined ? {} : {nextBefore:next})};
}

const foundational = new Set(['tenant-isolation','credential-isolation','financial-integrity','containment','test-integrity',
  'publication-authorization','audit-integrity','privileged-exception-integrity']);
export function foundationalRules(value:unknown) {
  const page=record(value);
  const rules=rows(page.rules);
  const seen=new Set<string>();
  const invalid=()=>new ApiError(0,'Foundational rule evidence could not be verified.');
  if(page.policyVersion!==1 || rules.length!==foundational.size)throw invalid();
  return rules.map(({rule,version,exceptionEligible,consequence})=>{
    if(typeof rule!=='string' || !foundational.has(rule) || seen.has(rule) || version!==1 ||
      exceptionEligible!==false || typeof consequence!=='string' || !consequence.trim() || consequence.length>512)throw invalid();
    seen.add(rule);
    return {rule,version,consequence};
  });
}

export function FoundationalRules() {
  const view=useRead('/api/v1/platform/governance/rules',foundationalRules);
  if(accessDenied(view.error))return null;
  return <Panel title="Foundational safeguards" actions={<button type="button" onClick={()=>void view.refetch()}>Refresh safeguards</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <><p>These rules are ineligible for exceptions under policy version 1.</p>
      <Table caption="Foundational safeguards and consequences" data={view.data} columns={[{key:'rule'},{key:'version'},{key:'consequence'}]}/></>}
  </Panel>;
}

export function InstallationGovernance() {
  const [before,setBefore] = useState<string>();
  const path = '/api/v1/platform/governance' + (before ? '?before=' + encodeURIComponent(before) : '');
  const view = useRead(path, raw => auditEvidence(raw,before));
  if (accessDenied(view.error)) return null;
  const data = view.error ? undefined : view.data;
  return <Panel title="Recent installation governance decisions" actions={<button type="button" onClick={() => void view.refetch()}>Refresh decisions</button>}>
    <Feedback error={view.error} pending={view.isPending}/>
    {data && <>
      <p>This view shows up to 100 installation decisions per page, in retained journal order.</p>
      {data.entries.length ? <Table caption="Retained installation decisions" data={data.entries} columns={[
        {key:'request',title:'Request ID'}, {key:'rule'}, {key:'outcome'}, {key:'observedAtUtc',title:'Observed at (UTC)'},
        {key:'policyDigest'}, {key:'artifactDigest'},
      ]}/> : <p>No retained installation decisions were returned.</p>}
      <button type="button" disabled={view.isFetching} onClick={() => downloadGovernancePage('installation-governance.json', {
        decisions:data.entries,hasMore:data.hasMore,source:'retained-operational-events',nextBefore:data.nextBefore,
      })}>Download decisions JSON</button>
      {before && <button type="button" onClick={() => setBefore(undefined)}>Latest decisions</button>}
      {data.nextBefore && <button type="button" onClick={() => setBefore(data.nextBefore)}>Earlier decisions</button>}
      {data.hasMore && !data.nextBefore && <p>Earlier retained decisions exist beyond the latest 100.</p>}
    </>}
  </Panel>;
}
