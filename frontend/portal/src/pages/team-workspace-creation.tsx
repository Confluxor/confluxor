import { useState } from 'react';
import { ApiError, record, sameId, uuid } from '../api';
import { useAction } from '../session';
import { Feedback, Panel } from '../ui';
import { setupName } from './personal-setup';

export const teamWorkspaceGrant = 'installation.workspaces.create';
type Intent = { version: 1; operation: string; action: 'create'; expectedRevision: 0; expectedGrantRevision: string; displayName: string };

export function teamWorkspaceReceipt(raw: unknown, operation: string) {
  const data = record(raw);
  if (Object.keys(data).length !== 3 || !sameId(data.operation, operation) || !uuid(data.workspace) || data.revision !== 1)
    throw new ApiError(0, 'The workspace creation receipt could not be verified.');
  return { workspace: data.workspace, revision: data.revision };
}

export function TeamWorkspaceCreation({ grantRevision }: { grantRevision: string }) {
  const [name, setName] = useState('');
  const [intent, setIntent] = useState<Intent | null>(null);
  const action = useAction<ReturnType<typeof teamWorkspaceReceipt>>();
  const normalizedName = setupName(name);

  function create() {
    if (!normalizedName || action.result) return;
    const command: Intent = intent ?? {
      version: 1, operation: crypto.randomUUID(), action: 'create', expectedRevision: 0,
      expectedGrantRevision: grantRevision, displayName: normalizedName,
    };
    setIntent(command);
    void action.run(async request => {
      try {
        return await request('/api/v1/platform/workspaces/changes',
          raw => teamWorkspaceReceipt(raw, command.operation), { method: 'POST', body: command });
      } catch (error) {
        if (error instanceof ApiError && error.status === 400) setIntent(null);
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
