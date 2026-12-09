import { useState } from 'react';
import { ApiError, id, query, record, rows, uuid, version } from '../api';
import { useRead } from '../session';
import { Feedback, Panel } from '../ui';

const pageSize = 50;

export function directoryPage(value: unknown) {
  const page = record(value);
  const entries = rows(page.entries);
  const ids = new Set<string>();
  const invalid = () => new ApiError(0, 'The workspace directory response could not be verified.');
  if (entries.length > pageSize || typeof page.asOfUtc !== 'string' || !Number.isFinite(Date.parse(page.asOfUtc))) throw invalid();
  const workspaces = entries.map(entry => {
    if (!uuid(entry.id) || !version(entry.membershipRevision) || (entry.relation !== 'active' && entry.relation !== 'invited')) throw invalid();
    const workspace = id(entry.id);
    if (ids.has(workspace)) throw invalid();
    ids.add(workspace);
    if (entry.displayName != null && (typeof entry.displayName !== 'string' || !entry.displayName.trim() || entry.displayName.length > 256)) throw invalid();
    return { workspace, label:entry.displayName ?? workspace, relation:entry.relation };
  });
  if (page.nextAfter !== null && (!uuid(page.nextAfter) || id(page.nextAfter) !== workspaces.at(-1)?.workspace)) throw invalid();
  return { workspaces, nextAfter:page.nextAfter, asOfUtc:page.asOfUtc };
}

export function WorkspaceDirectory({ open }: { open:(workspace: string) => void }) {
  const [cursors, setCursors] = useState<string[]>([]);
  const page = useRead('/api/v1/session/workspaces' + query({limit:pageSize, after:cursors.at(-1)}), directoryPage);
  const data = page.error ? undefined : page.data;
  return <Panel title="Your workspaces" actions={<button type="button" onClick={() => void page.refetch()}>Refresh directory</button>}>
    <Feedback pending={page.isPending} error={page.error}/>
    {data && <>
      {data.workspaces.length ? <ul>{data.workspaces.map(entry =>
        <li key={entry.workspace}><button type="button" onClick={() => open(entry.workspace)}>{entry.label}</button> · {entry.relation === 'invited' ? 'Invited' : 'Active'}</li>)}</ul> :
        <p>No workspaces on this page.</p>}
      <p className="meta">Directory as of <time dateTime={data.asOfUtc}>{data.asOfUtc}</time></p>
    </>}
    <div className="actions">
      <button type="button" disabled={!cursors.length} onClick={() => setCursors(cursors.slice(0, -1))}>Previous workspaces</button>
      <button type="button" disabled={!data?.nextAfter || cursors.includes(data.nextAfter)} onClick={() => {
        if (data?.nextAfter) setCursors([...cursors, data.nextAfter]);
      }}>More workspaces</button>
    </div>
  </Panel>;
}
