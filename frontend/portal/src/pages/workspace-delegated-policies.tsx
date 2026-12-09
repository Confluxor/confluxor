import { useRef, useState, type FormEvent } from 'react';
import { accessDenied, ApiError, digest, record, rows, sameId, text, utcTimestamp, uuid, version, workspacePath } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Panel, Table } from '../ui';

const invalid = () => new ApiError(0, 'Workspace policy evidence could not be verified.');
const ruleVersion = (value: unknown): value is number => version(value) && value >= 1 && value <= 1024;
const fundingClasses = ['Local', 'MeteredMonetary', 'PrepaidMonetaryCredit', 'Subscription'];
const fundingClass = (value: unknown): value is string => typeof value === 'string' && fundingClasses.includes(value);
const utcKey = (value: string) => value.replace(/(?:Z|\+00:00)$/, '').replace(/(\.\d*?[1-9])0+$|\.0+$/, '$1');
const reference = (value: unknown): value is string => typeof value === 'string' && /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(value);
function values(value: unknown, valid: (entry: unknown) => entry is string) {
  if (!Array.isArray(value) || value.length > 64 || !value.every(valid) || new Set(value).size !== value.length) throw invalid();
  return value;
}

function routing(raw: unknown, workspace: string) {
  const page = record(raw);
  if (page.version !== 2 || !sameId(page.workspace, workspace) || !version(page.revision) || !digest(page.installationRevision))
    throw invalid();
  const eligible = values(page.eligibleProviderRefs, reference);
  const allowed = page.allowedProviderRefs === null ? eligible : values(page.allowedProviderRefs, reference);
  const models = rows(page.eligibleModels).map(({ provider, model, revision, reference: ref }) => {
    if (!reference(provider) || !eligible.includes(provider) || !reference(model) || !reference(revision) || !digest(ref)) throw invalid();
    return { provider, model, revision, ref };
  });
  if (models.length > 64 || new Set(models.map(item => item.ref)).size !== models.length) throw invalid();
  const limit = page.routingLimit === null ? null : record(page.routingLimit);
  if (limit && limit.maximumFallbacks !== 0 && limit.maximumFallbacks !== 1) throw invalid();
  return { allowed, models, revision: page.revision, installation: page.installationRevision, operation: page.operation,
    fallback: limit?.maximumFallbacks === 0 ? 0 : 1, refs: limit === null ? null : values(limit.modelRevisionRefs, digest),
    funding: limit === null ? fundingClasses : values(limit.fundingClasses, fundingClass) };
}

function RoutingRestrictions({ path, workspace, policy }: { path: string; workspace: string; policy: ReturnType<typeof routing> }) {
  const models = policy.models.filter(item => policy.allowed.includes(item.provider));
  const [refs, select] = useState(policy.refs ?? models.map(item => item.ref));
  const [noFallback, setNoFallback] = useState(policy.fallback === 0);
  const [funding, setFunding] = useState(policy.funding);
  const change = useAction<number>();
  const pending = useRef<{ operation: string; selection: string; version: number } | null>(null);
  function submit() {
    const approved = models.filter(item => refs.includes(item.ref)).map(item => item.ref).sort();
    const maximumFallbacks = noFallback ? 0 : 1;
    const selectedFunding = [...funding].sort();
    const selection = JSON.stringify([approved, maximumFallbacks, selectedFunding]);
    const intent = pending.current?.selection === selection ? pending.current :
      { operation: crypto.randomUUID(), selection, version: policy.revision };
    pending.current = intent;
    const allowed = [...policy.allowed].sort();
    void change.run(request => request(path, raw => {
      const saved = routing(raw, workspace);
      if (!sameId(saved.operation, intent.operation) || saved.installation !== policy.installation ||
          saved.revision !== intent.version + 1 || saved.fallback !== maximumFallbacks ||
          saved.refs?.join(',') !== approved.join(',') || saved.allowed.join(',') !== allowed.join(',') ||
          saved.funding.join(',') !== selectedFunding.join(',')) throw invalid();
      return saved.revision;
    }, { method: 'POST', body: { version: 2, operation: intent.operation, expectedRevision: intent.version,
      expectedInstallationRevision: policy.installation, allowedProviderRefs: allowed,
      routingLimit: { maximumFallbacks, modelRevisionRefs: approved, fundingClasses: selectedFunding } } }));
  }
  return <fieldset disabled={change.busy}><legend>Approved model revisions</legend>
    <p>Policy revision {policy.revision}.</p>
    {models.map(item => <label key={item.ref} className="checkbox"><input type="checkbox" checked={refs.includes(item.ref)}
      onChange={event => select(event.target.checked ? [...refs, item.ref] : refs.filter(ref => ref !== item.ref))}/>
      {item.provider} · {item.model} · {item.revision}</label>)}
    <fieldset><legend>Allowed funding classes</legend>
      {fundingClasses.map(item => <label className="checkbox" key={item}><input type="checkbox" checked={funding.includes(item)}
        onChange={event => setFunding(event.target.checked ? [...funding, item] : funding.filter(value => value !== item))}/>{item}</label>)}
    </fieldset>
    <label className="checkbox"><input type="checkbox" checked={noFallback}
      onChange={event => setNoFallback(event.target.checked)}/>Disallow fallback dispatch</label>
    <Confirm label="Save routing restriction" action={submit}><p>Restrict this workspace to the selected qualified model revisions.</p></Confirm>
    <Feedback pending={change.busy} error={change.error}/>
  </fieldset>;
}

type Resource = { rule: string; version: number };
function governanceEvidence(raw: unknown, workspace: string, selection: Resource) {
  const page = record(raw);
  if (!sameId(page.workspace, workspace) || !sameId(page.rule, selection.rule) || page.policyVersion !== selection.version ||
      !digest(page.policyDigest) || !version(page.delegationRevision) || page.delegationRevision < 1) throw invalid();
  const entries = rows(page.rows);
  let previous = Number.MAX_SAFE_INTEGER;
  if (entries.length > 25) throw invalid();
  return entries.map(({ revision, transition, severity, recordedAtUtc }) => {
    if (!version(revision) || revision < 1 || revision >= previous || !reference(transition) ||
        !version(severity) || severity < 1 || severity > 4 || !utcTimestamp(recordedAtUtc)) throw invalid();
    previous = revision;
    return { revision, transition, severity, recordedAtUtc };
  });
}

function GovernanceEvidence({ workspace }: { workspace: string }) {
  const [selection, choose] = useState<Resource>();
  const root = workspacePath(workspace) + '/governance/evidence/';
  const read = useRead(selection ? root + selection.rule + '/' + selection.version : null,
    raw => governanceEvidence(raw, workspace, selection!));
  return <Panel title="Delegated governance evidence">
    <form className="filters" onSubmit={event => {
      event.preventDefault();
      const data = new FormData(event.currentTarget);
      const rule = data.get('rule'), policyVersion = Number(data.get('policyVersion'));
      if (uuid(rule) && ruleVersion(policyVersion)) choose({ rule, version: policyVersion });
    }} onChange={() => choose(undefined)}>
      <label>Governance rule ID<input name="rule" required maxLength={36}/></label>
      <label>Policy version<input name="policyVersion" type="number" min={1} max={1024} required/></label>
      <button type="submit">Read delegated evidence</button>
    </form>
    {selection && <><Feedback pending={read.isPending} error={read.error}/>
      {!read.error && read.data && <Table caption="Scoped governance decisions" data={read.data}/>}</>}
  </Panel>;
}

function delegation(raw: unknown, workspace: string, principal: string, rule: string) {
  const value = record(raw);
  if (!sameId(value.workspace, workspace) || !sameId(value.principal, principal) || !sameId(value.rule, rule) ||
      !ruleVersion(value.policyVersion) || !version(value.revision) || !digest(value.policyDigest) || !digest(value.grantRevision) ||
      !['active', 'withdrawn', 'unassigned'].includes(text(value.state)) ||
      !(value.expiresAtUtc === null || utcTimestamp(value.expiresAtUtc))) throw invalid();
  return { version: value.policyVersion, policy: value.policyDigest, revision: value.revision, grant: value.grantRevision,
    state: text(value.state), expiry: value.expiresAtUtc, operation: value.operation };
}

function GovernanceAdministration({ workspace }: { workspace: string }) {
  const [target, choose] = useState<{ principal: string; rule: string }>();
  const [expiry, setExpiry] = useState('');
  const change = useAction<string>();
  const pending = useRef<{ key: string; operation: string } | null>(null);
  const path = target && workspacePath(workspace) + '/governance/delegations/' + target.principal + '/' + target.rule;
  const read = useRead(path ?? null, raw => delegation(raw, workspace, target!.principal, target!.rule));
  const selected = read.error ? undefined : read.data;
  function chooseTarget(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const data = new FormData(event.currentTarget);
    const principal = data.get('principal'), rule = data.get('rule');
    if (uuid(principal) && uuid(rule)) choose({ principal, rule });
  }
  function submit(active: boolean) {
    if (!target || !path || !selected || active && !utcTimestamp(expiry)) return;
    const state = active ? 'active' : 'withdrawn', expiresAtUtc = active ? expiry : null;
    const key = JSON.stringify([path, selected.revision, selected.grant, selected.policy, state, expiresAtUtc]);
    const old = pending.current;
    const operation = old?.key === key ? old.operation : crypto.randomUUID();
    pending.current = { key, operation };
    void change.run(request => request(path, raw => {
      const saved = delegation(raw, workspace, target.principal, target.rule);
      if (!sameId(saved.operation, operation) || saved.revision !== selected.revision + 1 || saved.version !== selected.version ||
          saved.policy !== selected.policy || saved.grant !== selected.grant || saved.state !== state ||
          (expiresAtUtc === null ? saved.expiry !== null : saved.expiry === null || utcKey(saved.expiry) !== utcKey(expiresAtUtc)))
        throw invalid();
      return saved.state;
    }, { method: 'POST', body: { version: 1, operation, state, expiresAtUtc, expectedRevision: selected.revision,
      expectedGrantRevision: selected.grant, policyVersion: selected.version, policyDigest: selected.policy } }));
  }
  return <Panel title="Manage governance evidence delegation">
    <form className="filters" onSubmit={chooseTarget} onChange={() => { choose(undefined); change.clear(); }}>
      <label>Recipient principal ID<input name="principal" required maxLength={36}/></label>
      <label>Rule ID<input name="rule" required maxLength={36}/></label>
      <button type="submit">Load governance delegation</button>
    </form>
    {target && <Feedback pending={read.isPending} error={read.error}/>}
    {selected && <>
      <Facts data={{ state: selected.state, policyVersion: selected.version, policyDigest: selected.policy, expiresAtUtc: selected.expiry }}/>
      <label>Expires at (UTC)<input value={expiry} onChange={event => setExpiry(event.target.value)} placeholder="2030-01-01T00:00:00Z"/></label>
      <Confirm label="Grant governance evidence read" disabled={change.busy || !utcTimestamp(expiry)} action={() => submit(true)}>
        <p>Allow the selected recipient to read evidence for this exact workspace rule and policy version.</p>
      </Confirm>
      {selected.state === 'active' && <Confirm label="Withdraw governance evidence read" disabled={change.busy} action={() => submit(false)}>
        <p>Remove the recipient’s access to the selected rule evidence.</p>
      </Confirm>}
      <Feedback pending={change.busy} error={change.error}/>
    </>}
  </Panel>;
}

export function WorkspaceDelegatedPolicies({ workspace, administrator }: { workspace: string; administrator: boolean }) {
  const path = '/api/v1/configuration/workspaces/' + workspace + '/providers/routing';
  const [opened, setOpened] = useState(false);
  const read = useRead(administrator && opened ? path : null, raw => routing(raw, workspace));
  return <>
    {administrator && <><Panel title="Workspace routing restrictions" actions={
      <button type="button" onClick={() => opened ? void read.refetch() : setOpened(true)}>Load routing policy</button>}>
      {opened && <Feedback pending={read.isPending} error={accessDenied(read.error) ? new ApiError(403) : read.error}/>}
      {!read.error && read.data && <RoutingRestrictions key={read.data.revision} path={path} workspace={workspace} policy={read.data}/>}
    </Panel><GovernanceAdministration workspace={workspace}/></>}
    <GovernanceEvidence workspace={workspace}/>
  </>;
}
