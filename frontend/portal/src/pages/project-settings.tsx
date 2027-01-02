import { useState } from 'react';
import { ApiError, id, query, record, rows, sameId, uuid, version, type Row } from '../api';
import { useAction, useRead, useScope } from '../session';
import { Confirm, Feedback, Panel, Refresh, Table, Pager, Field } from '../ui';
import { Icon } from '../icons';
import { keyColumns } from './data';

const pageSize = 50;
// Keep an unacknowledged operation retryable through navigation within the authenticated scope.
const operations = new WeakMap<ReturnType<typeof useScope>, Map<string, string>>();
type Member = { principal: string; revision: number; active: boolean };
type Profile = { id: string; revision: number; name: string };
type ValidName = (value: unknown) => value is string;

function member(value: unknown): Member {
  const { principal, revision, active } = record(value);
  if (!uuid(principal) || !version(revision) || revision === 0 || typeof active !== 'boolean') {
    throw new ApiError(0, 'The project member record could not be verified.');
  }
  return { principal, revision, active };
}

function profile(value: unknown, validName: ValidName): Profile {
  const { id, revision, name } = record(value);
  if (!uuid(id) || !version(revision) || revision === 0 || !validName(name)) {
    throw new ApiError(0, 'The code profile record could not be verified.');
  }
  return { id, revision, name };
}

function settingPage<T>(value: unknown, field: string, decode: (row: Row) => T, identity: (row: T) => string,
  cursor?: string) {
  const page = record(value);
  const entries = rows(page[field]).map(decode);
  const ids = entries.map(entry => id(identity(entry)));
  const after = page.after;
  if (entries.length > pageSize || ids.some((current, index) => current <= (ids[index - 1] ?? cursor ?? '')) ||
      (after !== null && (entries.length !== pageSize || !sameId(after, ids.at(-1))))) {
    throw new ApiError(0, 'The project settings page could not be verified.');
  }
  return { entries, after: uuid(after) ? id(after) : undefined };
}

function useSettingPages() {
  const [pages, setPages] = useState<string[]>([]);
  return { pages, setPages, cursor: pages.at(-1) };
}

function PageButtons({ pages, after, move, busy }: {
  pages: string[]; after?: string; move: (next: string[]) => void; busy: boolean;
}) {
  return <Pager meta={`Page ${pages.length + 1}`}
    previous={{ disabled: busy || pages.length === 0, go: () => move(pages.slice(0, -1)) }}
    next={{ disabled: busy || !after, go: () => { if (after) move([...pages, after]); } }}/>;
}

function useSettingMutation<T>(path: string) {
  const scope = useScope();
  const action = useAction<T>();
  function save(intent: Row, decode: (raw: unknown) => T, accepted: () => void) {
    if (action.busy || scope.signal.aborted) return;
    const key = JSON.stringify([path, intent]);
    const pending = operations.get(scope) ?? new Map<string, string>();
    const operation = pending.get(key) ?? crypto.randomUUID();
    pending.set(key, operation);
    operations.set(scope, pending);
    void action.run(async (request, signal) => {
      const receipt = await request(path, decode, { method: 'POST', body: { ...intent, operation } });
      signal.throwIfAborted();
      pending.delete(key);
      accepted();
      return receipt;
    });
  }
  return { ...action, save };
}

function ProjectMembers({ path }: { path: string }) {
  const { pages, setPages, cursor } = useSettingPages();
  const [principal, setPrincipal] = useState('');
  const result = useRead(path + query({ limit: pageSize, after: cursor }), value =>
    settingPage(value, 'members', member, row => row.principal, cursor));
  const data = result.error ? undefined : result.data;
  const action = useSettingMutation<Member>(path);
  const busy = result.isFetching || action.busy;
  const duplicate = data?.entries.some(row => sameId(row.principal, principal));

  function change(target: string, expectedRevision: number, active: boolean) {
    if (!data || busy || !uuid(target) || expectedRevision >= Number.MAX_SAFE_INTEGER) return;
    action.save({ principal: id(target), expectedRevision, active }, raw => {
      const receipt = member(raw);
      if (!sameId(receipt.principal, target) || receipt.revision !== expectedRevision + 1 || receipt.active !== active) {
        throw new ApiError(0, 'The project member receipt did not match the requested change.');
      }
      return receipt;
    }, () => { if (expectedRevision === 0) setPrincipal(''); });
  }

  return <Panel title="Project members" actions={<Refresh query={result}>Refresh project members</Refresh>}>
    <Feedback error={result.error} pending={result.isPending}/>
    {data && <>
      <Table caption="Project members" data={data.entries}
        columns={[...keyColumns('principal'), { key: 'active', title: 'Access', render: row => row.active ? 'Active' : 'Inactive' },
          ...keyColumns('revision')]} actions={raw => {
          const row = member(raw);
          const label = row.active ? 'Revoke access' : 'Grant access';
          return <Confirm key={`${row.principal}:${row.revision}:${row.active}`} label={label}
            disabled={busy || row.revision >= Number.MAX_SAFE_INTEGER}
            action={() => change(row.principal, row.revision, !row.active)}>
            <p>{label} for workspace member {row.principal} at revision {row.revision}.</p>
          </Confirm>;
        }}/>
      <PageButtons pages={pages} after={data.after} move={setPages} busy={busy}/>
      <fieldset className="stack narrow" disabled={busy}>
        <legend>Add a project member</legend>
        <label>Workspace member ID<input maxLength={36} value={principal} onChange={event => setPrincipal(event.target.value)}/></label>
        {duplicate && <p role="status">Use the access action for this existing project member.</p>}
        <Confirm label="Add project member" disabled={!uuid(principal) || duplicate} action={() => change(principal, 0, true)}>
          <p>Grant project access to workspace member {principal}.</p>
        </Confirm>
      </fieldset>
      <Feedback error={action.error} pending={action.busy}/>
      {action.result && <p role="status">Project access {action.result.active ? 'granted' : 'revoked'} for {action.result.principal}.</p>}
    </>}
    {!data && cursor && <button type="button" onClick={() => setPages([])}>Return to first page</button>}
  </Panel>;
}

function CodeProfiles({ path, manage, validName }: { path: string; manage: boolean; validName: ValidName }) {
  const { pages, setPages, cursor } = useSettingPages();
  const [editing, setEditing] = useState<Profile>();
  const [name, setName] = useState('');
  const [policy, setPolicy] = useState('');
  const result = useRead(path + query({ limit: pageSize, after: cursor }), value =>
    settingPage(value, 'profiles', raw => profile(raw, validName), row => row.id, cursor));
  const data = result.error ? undefined : result.data;
  const unavailable = result.error instanceof ApiError && result.error.status === 404;
  const action = useSettingMutation<Profile>(path);
  const busy = result.isFetching || action.busy;
  const current = data?.entries.find(row => sameId(row.id, editing?.id) && row.revision === editing?.revision);
  const canSave = manage && !busy && !!data && validName(name) && uuid(policy) &&
    (!editing || !!current && current.revision < Number.MAX_SAFE_INTEGER);

  function select(row?: Profile) {
    setEditing(row);
    setName(row?.name ?? '');
    setPolicy('');
  }

  function choose(row?: Profile) {
    action.clear();
    select(row);
  }

  function save() {
    if (!canSave) return;
    const expectedRevision = current?.revision ?? 0;
    action.save({ ...(current ? { profile: id(current.id) } : {}), expectedRevision, name, policy: id(policy) }, raw => {
      const receipt = profile(raw, validName);
      if ((current && !sameId(receipt.id, current.id)) || receipt.revision !== expectedRevision + 1 || receipt.name !== name) {
        throw new ApiError(0, 'The code profile receipt did not match the requested change.');
      }
      return receipt;
    }, () => select());
  }

  return <Panel title="Code profiles" actions={<Refresh query={result}>Refresh code profiles</Refresh>}>
    {unavailable ? <Feedback empty="Code profiles are unavailable for this project."/> :
      <Feedback error={result.error} pending={result.isPending}/>}
    {data && <>
      <Table caption="Code profiles" data={data.entries} columns={keyColumns('name', 'id', 'revision')}
        actions={manage ? raw => {
          const row = profile(raw, validName);
          return <button type="button" className="icon" title="Edit" disabled={busy} aria-label={`Edit code profile ${row.name}`}
            aria-pressed={sameId(row.id, current?.id)} onClick={() => choose(row)}><Icon name="pencil"/></button>;
        } : undefined}/>
      <PageButtons pages={pages} after={data.after} busy={busy} move={next => { choose(); setPages(next); }}/>
      {manage && <fieldset className="stack form" disabled={busy}>
        <legend>{editing ? 'Edit code profile' : 'Create code profile'}</legend>
        {editing && !current && <p role="status">The selected revision changed. Select the current profile before saving.</p>}
        <Field key={`name ${action.result?.revision ?? 0} ${editing?.id ?? ''}`} label="Profile name"
          error={validName(name) ? undefined : 'Enter a profile name of up to 120 characters without leading or trailing whitespace or control characters.'}>
          <input maxLength={120} value={name} onChange={event => setName(event.target.value)}/>
        </Field>
        <Field key={`policy ${action.result?.revision ?? 0} ${editing?.id ?? ''}`} label="Enrolled policy ID"
          error={uuid(policy) ? undefined : 'Enter the enrolled policy ID from your operator: 36 characters. The all-zero example is not an ID.'}>
          <input maxLength={36} value={policy} onChange={event => setPolicy(event.target.value)}/>
        </Field>
        <p className="meta">The saved policy ID is not shown here. Enter it each time you save.</p>
        <div className="actions">
          <Confirm label={editing ? 'Save code profile' : 'Create code profile'} disabled={!canSave} action={save}>
            <p>{editing ? `Update revision ${editing.revision} of ${editing.name} to` : 'Create'} {name} using enrolled policy {policy}.</p>
          </Confirm>
          {editing && <button type="button" onClick={() => choose()}>Cancel edit</button>}
        </div>
      </fieldset>}
      <Feedback error={action.error} pending={action.busy}/>
      {action.result && <p role="status">Code profile {action.result.name} saved at revision {action.result.revision}.</p>}
    </>}
    {!data && cursor && <button type="button" onClick={() => { choose(); setPages([]); }}>Return to first page</button>}
  </Panel>;
}

export function ProjectSettings({ path, name, shared, administrator, validName }: {
  path: string; name: string; shared: boolean; administrator: boolean; validName: ValidName;
}) {
  const manageProfiles = !shared || administrator;
  return <section aria-label={`Settings for ${name}`}>
    <h2>{name} settings</h2>
    {shared && administrator && <ProjectMembers path={path + '/members'}/>}
    <CodeProfiles key={manageProfiles ? 'manage' : 'read'} path={path + '/profiles'}
      manage={manageProfiles} validName={validName}/>
  </section>;
}
