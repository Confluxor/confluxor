import { useEffect, useState } from 'react';
import { ApiError, digest, record, sameId, uuid, version, workspacePath } from '../api';
import { useAction, useRead } from '../session';
import { Feedback, Panel } from '../ui';

type State = 'active' | 'withdrawn';
type Intent = { version: 1; operation: string; principal: string; resource: string; operations: ['workspace.providers.read'];
  expectedRevision: number; expectedGrantRevision: string; state: State; expiresAtUtc?: string };
const invalid = () => new ApiError(0, 'Provider delegation could not be verified.');
type PendingCommand = { intent: Intent; rejection?: 400 | 409 | 422 };
type WorkspaceCommands = { selected: string; byRecipient: Map<string, PendingCommand> };
const pending = new WeakMap<AbortSignal, Map<string, WorkspaceCommands>>();

function remember(lifetime: AbortSignal, key: string, command: PendingCommand) {
  if (lifetime.aborted) return;
  let session = pending.get(lifetime);
  if (!session) {
    session = new Map();
    pending.set(lifetime, session);
    lifetime.addEventListener('abort', () => pending.delete(lifetime), { once: true });
  }
  const principal = command.intent.principal.toLowerCase();
  let workspace = session.get(key);
  if (!workspace) {
    workspace = { selected: principal, byRecipient: new Map() };
    session.set(key, workspace);
  }
  workspace.byRecipient.set(principal, command);
}

function forget(lifetime: AbortSignal, key: string, intent: Intent) {
  const commands = pending.get(lifetime)?.get(key)?.byRecipient;
  const principal = intent.principal.toLowerCase();
  if (commands?.get(principal)?.intent.operation === intent.operation) commands.delete(principal);
}

function authorityKey(actor: string, workspace: string) { return actor.toLowerCase() + '/' + workspace.toLowerCase(); }

export function decodeProviderDelegation(raw: unknown, workspace: string, principal: string) {
  const data = record(raw);
  if (!sameId(data.workspace, workspace) || !sameId(data.principal, principal) ||
    !version(data.revision) || !digest(data.grantRevision) || data.grantRevision.toLowerCase() !== data.grantRevision ||
    data.state !== 'active' && data.state !== 'withdrawn' && data.state !== 'unassigned' ||
    (data.state === 'unassigned') !== (data.revision === 0) ||
    (data.expiresAtUtc !== null && (data.state !== 'active' || typeof data.expiresAtUtc !== 'string' || !Number.isFinite(Date.parse(data.expiresAtUtc)))))
    throw invalid();
  return { revision: data.revision, grant: data.grantRevision, state: data.state, expiry: data.expiresAtUtc };
}

export function decodeDelegatedProviderEligibility(raw: unknown, workspace: string) {
  const data = record(raw);
  const refs = data.effectiveProviderRefs;
  if (!sameId(data.workspace, workspace) || !version(data.policyRevision) || !Array.isArray(refs) || refs.length > 64 ||
    refs.some(ref => typeof ref !== 'string' || !/^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(ref)) ||
    new Set(refs).size !== refs.length || Object.keys(data).length !== 3) throw invalid();
  return { revision: data.policyRevision, providers: refs as string[] };
}

function decodeReceipt(raw: unknown, intent: Intent) {
  const row = record(raw);
  if (!sameId(row.workspace, intent.resource) || !sameId(row.principal, intent.principal) ||
    !sameId(row.operation, intent.operation) || row.revision !== intent.expectedRevision + 1) throw invalid();
  return { revision: row.revision, operation: intent.operation };
}

export default function WorkspaceProviderDelegations({ workspace, actor, lifetime, administrator }: {
  workspace: string; actor: string; lifetime: AbortSignal; administrator: boolean;
}) {
  const root = workspacePath(workspace) + '/delegations';
  const [showProviders, setShowProviders] = useState(false);
  const delegated = useRead(showProviders ? root + '/provider-eligibility' : null,
    value => decodeDelegatedProviderEligibility(value, workspace), { poll: 30_000 });
  return <>
    <Panel title="My delegated provider eligibility" actions={<button type="button" onClick={() => {
      if (showProviders) void delegated.refetch(); else setShowProviders(true);
    }}>{showProviders ? 'Refresh delegated providers' : 'View delegated providers'}</button>}>
      {showProviders && <><Feedback pending={delegated.isPending} error={delegated.error}/>
        {delegated.data && !delegated.error && (delegated.data.providers.length
          ? <ul>{delegated.data.providers.map(ref => <li key={ref}>{ref}</li>)}</ul>
          : <p>No effective provider references.</p>)}</>}
    </Panel>
    {administrator && <DelegationAdmin workspace={workspace} actor={actor} lifetime={lifetime} root={root}/>}
  </>;
}

function DelegationAdmin({ workspace, actor, lifetime, root }: { workspace: string; actor: string; lifetime: AbortSignal; root: string }) {
  const key = authorityKey(actor, workspace);
  const sessionWorkspace = pending.get(lifetime)?.get(key);
  const [principal, setPrincipal] = useState<string | null>(() => sessionWorkspace?.selected ?? null);
  const [saved, setSaved] = useState(() => sessionWorkspace?.byRecipient.get(sessionWorkspace.selected));
  const [target, setTarget] = useState(() => principal ?? '');
  const intent = saved?.intent;
  const [expiry, setExpiry] = useState(() => intent?.expiresAtUtc ?? '');
  const view = useRead(principal ? root + '/' + principal : null,
    value => decodeProviderDelegation(value, workspace, principal!));
  const action = useAction<ReturnType<typeof decodeReceipt>>();
  const recovery = useAction<boolean>(false);
  const current = view.error ? undefined : view.data;
  const changedGrant = !!intent && !!current && intent.expectedGrantRevision !== current.grant;
  const needsReview = changedGrant || saved?.rejection !== undefined;
  const busy = action.busy || recovery.busy;
  const targetUnavailable = [view.error, recovery.error, action.error]
    .some(error => error instanceof ApiError && error.status === 404);
  const canSelect = !intent || needsReview || targetUnavailable;
  const validTarget = uuid(target) && !sameId(target, actor);
  const validExpiry = expiry === '' || /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,6})?Z$/u.test(expiry) && Number.isFinite(Date.parse(expiry));

  useEffect(() => {
    if (intent && action.result?.operation === intent.operation) forget(lifetime, key, intent);
  }, [action.result, intent, key, lifetime]);

  function selectTarget() {
    if (!validTarget || !canSelect || busy) return;
    if (sameId(target, principal)) {
      void view.refetch();
      return;
    }
    const selected = target.toLowerCase();
    const session = pending.get(lifetime)?.get(key);
    const retained = session?.byRecipient.get(selected);
    if (session) session.selected = selected;
    action.clear();
    recovery.clear();
    setPrincipal(selected);
    setSaved(retained);
    setExpiry(retained?.intent.expiresAtUtc ?? '');
  }

  function change(state: State) {
    if (principal === null || !current || needsReview || lifetime.aborted) return;
    const command: Intent = intent ?? { version: 1, operation: crypto.randomUUID(), principal, resource: workspace,
      operations: ['workspace.providers.read'], expectedRevision: current.revision, expectedGrantRevision: current.grant, state,
      ...(state === 'active' && expiry !== '' ? { expiresAtUtc: expiry } : {}) };
    remember(lifetime, key, { intent: command });
    setSaved({ intent: command });
    void action.run(async (request, signal) => {
      try {
        return await request(root + '/changes', value => decodeReceipt(value, command), { method: 'POST', body: command });
      } catch (error) {
        if (!signal.aborted && error instanceof ApiError && (error.status === 400 || error.status === 409 || error.status === 422)) {
          const rejected = { intent: command, rejection: error.status } as const;
          remember(lifetime, key, rejected);
          setSaved(rejected);
        }
        throw error;
      }
    });
  }

  function reviewAndEdit(command: Intent) {
    void recovery.run(async (_request, signal) => {
      await view.refetch({ throwOnError: true });
      signal.throwIfAborted();
      forget(lifetime, key, command);
      setSaved(undefined);
      action.clear();
      return true;
    });
  }

  return <Panel title="Manage workspace provider read grants">
    <form className="stack narrow" onSubmit={event => { event.preventDefault(); selectTarget(); }}>
      <label>Member principal UUID<input value={target} required disabled={busy || !canSelect}
        onChange={event => setTarget(event.target.value)}/></label>
      <button type="submit" disabled={!validTarget || busy || !canSelect}>Read member delegation</button>
    </form>
    <Feedback pending={principal !== null && view.isPending || busy} error={recovery.error ?? view.error ?? action.error}/>
    {current && <fieldset disabled={busy || view.isFetching}>
      <legend>Recorded workspace provider read</legend>
      <p>{current.state} at revision {current.revision}{current.expiry ? ` through ${current.expiry}` : ''}</p>
      {!intent && <><label>Optional expiry in UTC<input value={expiry} onChange={event => setExpiry(event.target.value)} placeholder="2026-12-10T16:00:00Z"/></label>
        <button type="button" disabled={!validExpiry} onClick={() => change('active')}>Grant provider read</button>
        <button type="button" disabled={current.state !== 'active'} onClick={() => change('withdrawn')}>Withdraw provider read</button></>}
      {intent && !needsReview && !action.result && <button type="button" onClick={() => change(intent.state)}>Retry delegation command</button>}
    </fieldset>}
    {intent && needsReview && <>
      <p role="status">The recorded delegation must be refreshed before editing the rejected command.</p>
      <button type="button" disabled={busy} onClick={() => reviewAndEdit(intent)}>Refresh recorded delegation and edit</button>
    </>}
    {action.result && <><p role="status">Delegation recorded at revision {action.result.revision}.</p>
      <button type="button" onClick={() => { setSaved(undefined); action.clear(); }}>Review another change</button></>}
  </Panel>;
}
