import { useEffect, useState } from 'react';
import { ApiError, record, sameId, uuid } from '../api';
import { useAction } from '../session';
import { Feedback, Panel } from '../ui';
import { setupName } from './personal-setup';

export const teamWorkspaceGrant = 'installation.workspaces.create';
type Intent = { version: 1; operation: string; action: 'create'; expectedRevision: 0; expectedGrantRevision: string; displayName: string };

// Capability checks replace the panel and request scope. Keep unresolved commands
// for the same signed-in principal and grant activation until that session ends.
const sessionIntents = new WeakMap<AbortSignal, Map<string, Intent>>();

function remember(lifetime: AbortSignal, key: string, intent: Intent) {
  if (lifetime.aborted) return;
  let commands = sessionIntents.get(lifetime);
  if (!commands) {
    commands = new Map();
    sessionIntents.set(lifetime, commands);
    lifetime.addEventListener('abort', () => sessionIntents.delete(lifetime), { once: true });
  }
  commands.set(key, intent);
}

function forget(lifetime: AbortSignal, key: string, operation: string) {
  const commands = sessionIntents.get(lifetime);
  if (commands?.get(key)?.operation === operation) commands.delete(key);
}


export function teamWorkspaceReceipt(raw: unknown, operation: string) {
  const data = record(raw);
  if (Object.keys(data).length !== 3 || !sameId(data.operation, operation) || !uuid(data.workspace) || data.revision !== 1)
    throw new ApiError(0, 'The workspace creation receipt could not be verified.');
  return { workspace: data.workspace, revision: data.revision };
}

export function TeamWorkspaceCreation({ grantRevision, principal, lifetime }: {
  grantRevision: string; principal: string; lifetime: AbortSignal;
}) {
  const key = principal.toLowerCase() + '/' + grantRevision;
  const [intent, setIntent] = useState<Intent | null>(() => sessionIntents.get(lifetime)?.get(key) ?? null);
  const [name, setName] = useState(() => intent?.displayName ?? '');
  const action = useAction<ReturnType<typeof teamWorkspaceReceipt>>();
  const normalizedName = setupName(name);

  useEffect(() => {
    if (action.result && intent) forget(lifetime, key, intent.operation);
  }, [action.result, intent, key, lifetime]);

  function create() {
    if (!normalizedName || action.result || lifetime.aborted) return;
    const command: Intent = intent ?? sessionIntents.get(lifetime)?.get(key) ?? {
      version: 1, operation: crypto.randomUUID(), action: 'create', expectedRevision: 0,
      expectedGrantRevision: grantRevision, displayName: normalizedName,
    };
    remember(lifetime, key, command);
    setIntent(command);
    void action.run(async request => {
      try {
        return await request('/api/v1/platform/workspaces/changes',
          raw => teamWorkspaceReceipt(raw, command.operation), { method: 'POST', body: command });
      } catch (error) {
        if (error instanceof ApiError && error.status === 400) {
          forget(lifetime, key, command.operation);
          setIntent(null);
        }
        throw error;
      }
    });
  }

  return <Panel title="Create a team workspace">
    <Feedback error={action.error} pending={action.busy}/>
    {action.result ?
      <><p>Workspace created. Workspace ID <code>{action.result.workspace}</code></p>
        <button type="button" onClick={() => { setName(''); setIntent(null); action.clear(); }}>Create another workspace</button></> :
      <form className="stack narrow" onSubmit={event => { event.preventDefault(); create(); }}>
        <label>Workspace name<input value={name} required maxLength={128} disabled={action.busy || !!intent}
          onChange={event => setName(event.target.value)}/></label>
        {intent && <p>Operation <code>{intent.operation}</code></p>}
        <button type="submit" disabled={!normalizedName || action.busy}>{intent ? 'Retry creation' : 'Create workspace'}</button>
      </form>}
  </Panel>;
}
