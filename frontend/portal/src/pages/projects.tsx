import { useState } from 'react';
import { ApiError, id, query, record, rows, sameId, uuid } from '../api';
import { membership } from '../auth';
import { useAction, useRead, useScope, useWorkspace } from '../session';
import { Confirm, Feedback, Heading, Panel, Refresh, Table } from '../ui';
import { keyColumns } from './data';
import { ProjectSettings } from './project-settings';
import { EngineeringIntent } from './engineering-intent';

type Visibility = 'personal' | 'shared';
const pageSize = 50;
const columns = keyColumns('name', 'visibility', 'owner', 'id');
// Navigation can interrupt receipt delivery. Keep retry keys in the current authenticated scope only.
const projectOperations = new WeakMap<ReturnType<typeof useScope>, ReadonlyMap<string, string>>();
const validProjectName = (value: unknown): value is string => typeof value === 'string' && value.length > 0 && value.length <= 120 &&
  !/^\p{White_Space}|\p{White_Space}$|\p{Cc}/u.test(value);

function project(value: unknown, workspace: string, principal: string) {
  const row = record(value);
  const { id, owner, name, visibility } = row;
  if (!sameId(row.workspace, workspace) || !uuid(id) || !uuid(owner) || !validProjectName(name) ||
      (visibility !== 'personal' && visibility !== 'shared') || (visibility === 'personal' && !sameId(owner, principal))) {
    throw new ApiError(0, 'The project could not be verified in this workspace.');
  }
  return { id, owner, name, visibility };
}

function projectPage(value: unknown, workspace: string, principal: string, cursor: string | undefined) {
  const { projects: rawProjects, after, personalCreationAllowed } = record(value);
  const projects = rows(rawProjects).map(row => project(row, workspace, principal));
  if (typeof personalCreationAllowed !== 'boolean' || projects.length > pageSize || (after !== null && (!sameId(after, projects.at(-1)?.id) || projects.length !== pageSize)) ||
      projects.some(row => sameId(row.id, cursor)) || new Set(projects.map(row => row.id.toLowerCase())).size !== projects.length) {
    throw new ApiError(0, 'The project page could not be verified.');
  }
  return { projects, after: uuid(after) ? after : undefined, personalCreationAllowed };
}

export function Projects({ workspace, principal }: { workspace: string; principal: string }) {
  const base = useWorkspace();
  const path = base + '/projects';
  const [pages, setPages] = useState<string[]>([]);
  const [selectedProject, selectProject] = useState<string>();
  const cursor = pages.at(-1);
  const result = useRead(path + query({ limit: pageSize, after: cursor }), value => projectPage(value, workspace, principal, cursor));
  const member = useRead(base + '/membership', value => membership(value, workspace, principal));
  const data = result.error ? undefined : result.data;
  const unavailable = result.error instanceof ApiError && result.error.status === 404;
  const active = !member.error && member.data?.active === true;
  const administrator = active && member.data?.administrator === true;
  const selected = active ? data?.projects.find(row => sameId(row.id, selectedProject)) : undefined;
  if (selectedProject && (!active || result.error || (data && !selected))) selectProject(undefined);
  function page(next: string[]) {
    selectProject(undefined);
    setPages(next);
  }
  return <><Heading title="Projects" description="View projects and manage project access and code profiles."/>
    <EngineeringIntent principal={principal} available={active && !!data?.projects.length}/>
    <Panel title="Visible projects" actions={<Refresh query={result}>Refresh projects</Refresh>}>
      {unavailable ? <Feedback empty="Projects are unavailable in this workspace."/> :
        <Feedback error={result.error} pending={result.isPending}/>}
      {data && <><Table caption="Visible projects" data={data.projects} columns={columns} actions={active ? row =>
        <button type="button" aria-label={`Settings for ${String(row.name)}`}
          aria-pressed={sameId(row.id, selected?.id)} onClick={() => selectProject(sameId(row.id, selectedProject) ? undefined : id(row.id))}>
          Settings
        </button> : undefined}/>
        <div className="actions"><span className="meta">Page {pages.length + 1}</span>
          <button type="button" disabled={pages.length === 0} onClick={() => page(pages.slice(0, -1))}>Previous page</button>
          <button type="button" disabled={!data.after} onClick={() => {
            const next = data.after;
            if (next) page([...pages, next]);
          }}>Next page</button></div></>}
      {!data && cursor && <button type="button" onClick={() => page([])}>Return to first page</button>}
    </Panel>
    {selected && <ProjectSettings key={id(selected.id)} path={path + '/' + id(selected.id)} name={selected.name}
      shared={selected.visibility === 'shared'} administrator={administrator} validName={validProjectName}/>}
    {data && <CreateProject path={path} workspace={workspace} principal={principal}
      personalCreationAllowed={data.personalCreationAllowed} enabled={active}
      administrator={administrator} membershipError={member.error}/>}
  </>;
}

function CreateProject({ path, workspace, principal, personalCreationAllowed, enabled, administrator, membershipError }: {
  path: string; workspace: string; principal: string; personalCreationAllowed: boolean;
  enabled: boolean; administrator: boolean; membershipError: Error | null;
}) {
  const scope = useScope();
  const [name, setName] = useState('');
  const [selection, setVisibility] = useState<Visibility>('personal');
  const visibility = personalCreationAllowed ? selection : 'shared';
  const [operations, setOperations] = useState(() => projectOperations.get(scope));
  const { busy, error, result, run } = useAction<ReturnType<typeof project>>();
  const key = JSON.stringify([name, visibility]);
  const existing = operations?.get(key);
  const canCreate = enabled && validProjectName(name) && (visibility === 'personal' || administrator);

  function remember(operation?: string) {
    const next = new Map(projectOperations.get(scope));
    if (operation === undefined) next.delete(key);
    else next.set(key, operation);
    projectOperations.set(scope, next);
    setOperations(next);
  }

  function create() {
    if (busy || !canCreate || scope.signal.aborted) return;
    const operation = projectOperations.get(scope)?.get(key) ?? crypto.randomUUID();
    const intent = { operation, name, visibility };
    remember(operation);
    void run(async (request, signal) => {
      const created = await request(path, value => {
        const receipt = project(value, workspace, principal);
        if (!sameId(receipt.owner, principal) || receipt.name !== intent.name || receipt.visibility !== intent.visibility) {
          throw new ApiError(0, 'The project receipt does not match the requested creation.');
        }
        return receipt;
      }, { method: 'POST', body: intent });
      signal.throwIfAborted();
      remember();
      setName('');
      return created;
    });
  }

  return <Panel title="Create project"><fieldset disabled={!enabled || busy} className="stack narrow">
    <legend>Project details</legend>
    <label>Project name<input maxLength={120} value={name} onChange={event => setName(event.target.value)}/></label>
    {name && !validProjectName(name) && <p role="status">Use a name of up to 120 characters without leading or trailing whitespace or control characters.</p>}
    <label>Visibility<select value={visibility} onChange={event => setVisibility(event.target.value === 'shared' ? 'shared' : 'personal')}>
      <option value="personal" disabled={!personalCreationAllowed}>Personal</option>
      <option value="shared" disabled={!administrator}>Shared (workspace administrators)</option>
    </select></label>
    <Confirm label={existing ? 'Retry project creation' : 'Create project'} disabled={!canCreate || busy} action={create}>
      <p>Create a {visibility} project named {name} in this workspace.</p>
    </Confirm>
  </fieldset>
    <Feedback error={membershipError ?? error} pending={busy}/>
    {error && existing && <p>Retry with the same name and visibility to check the original request.</p>}
    {result && <p role="status">Project {result.name} created.</p>}
  </Panel>;
}
