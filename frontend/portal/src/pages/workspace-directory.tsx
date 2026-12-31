import { useState } from 'react';
import { WorkspaceName } from './workspace-name';
import { setupName } from './personal-setup';
import { ApiError, id, query, record, rows, sameId, uuid, version, workspacePath } from '../api';
import { useRead } from '../session';
import { Facts, Feedback, Panel } from '../ui';
import { t } from '../i18n';

const pageSize = 50;

export function directoryPage(value: unknown) {
  const page = record(value);
  const entries = rows(page.entries);
  const ids = new Set<string>();
  const invalid = () => new ApiError(0, t('The workspace directory response could not be verified.'));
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
  const personal = page.defaultPersonalWorkspace;
  if (personal != null && (!uuid(personal) || workspaces.some(entry => sameId(entry.workspace,personal) && entry.relation !== 'active'))) throw invalid();
  return { workspaces, personal:personal == null ? null : id(personal), nextAfter:page.nextAfter, asOfUtc:page.asOfUtc };
}

export function WorkspaceDirectory({ open }: { open:(workspace: string) => void }) {
  const [cursors, setCursors] = useState<string[]>([]);
  const page = useRead('/api/v1/session/workspaces' + query({limit:pageSize, after:cursors.at(-1)}), directoryPage);
  const data = page.error ? undefined : page.data;
  const personal = data?.personal;
  return <Panel title={t('Your workspaces')} actions={<button type="button" onClick={() => void page.refetch()}>{t('Refresh directory')}</button>}>
    <Feedback pending={page.isPending} error={page.error}/>
    {data && <>
      {personal && <button type="button" onClick={() => open(personal)}>{t('Open default personal workspace')}</button>}
      {data.workspaces.length ? <ul>{data.workspaces.map(entry =>
        <li key={entry.workspace}><button type="button" onClick={() => open(entry.workspace)}><bdi>{entry.label}</bdi></button> · {entry.relation === 'invited' ? t('Invited') : t('Active')}</li>)}</ul> :
        <p>{t('No workspaces on this page.')}</p>}
      <p className="meta">{t('Directory as of')} <time dir="ltr" dateTime={data.asOfUtc}>{data.asOfUtc}</time></p>
    </>}
    <div className="actions">
      <button type="button" disabled={!cursors.length} onClick={() => setCursors(cursors.slice(0, -1))}>{t('Previous workspaces')}</button>
      <button type="button" disabled={!data?.nextAfter || cursors.includes(data.nextAfter)} onClick={() => {
        if (data?.nextAfter) setCursors([...cursors, data.nextAfter]);
      }}>{t('More workspaces')}</button>
    </div>
  </Panel>;
}

export function readWorkspaceSettings(value:unknown, workspace:string) {
  const result = record(value);
  if (!sameId(result.workspace,workspace)) throw new ApiError(0,'Workspace settings could not be verified.');
  if (result.policyRevision !== undefined) {
    if (typeof result.policyRevision !== 'string' || !/^[a-f0-9]{64}$/.test(result.policyRevision) ||
        !['managed','declarative'].includes(String(result.ownership)) || !version(result.revision) ||
        result.revision>=Number.MAX_SAFE_INTEGER || !(result.displayName == null ||
          typeof result.displayName==='string' && setupName(result.displayName)===result.displayName))
      throw new ApiError(0,'Enrolled workspace settings could not be verified.');
    return {workspace, ownership:String(result.ownership), revision:result.revision, policy:result.policyRevision,
      displayName:typeof result.displayName==='string' ? result.displayName : undefined};
  }
  if (result.ownership === 'bootstrap' && result.revision === 1 && typeof result.displayName === 'string' &&
      result.displayName.trim() && result.displayName.length <= 128)
    return {workspace, ownership:'bootstrap', revision:1, displayName:result.displayName};
  if (result.ownership === 'declarative' && result.revision === 0 && result.displayName == null)
    return {workspace, ownership:'declarative', revision:0};
  throw new ApiError(0,'Workspace settings could not be verified.');
}

export function WorkspaceSettings({ workspace, administrator=false }: { workspace:string; administrator?:boolean }) {
  const [opened,setOpened] = useState(false);
  const view = useRead(opened ? workspacePath(workspace)+'/settings' : null,value => readWorkspaceSettings(value,workspace));
  return <Panel title="Workspace settings" actions={<button type="button" onClick={() => {
    if (opened) void view.refetch(); else setOpened(true);
  }}>{opened ? 'Refresh workspace settings' : 'View workspace settings'}</button>}>
    {opened && <><Feedback pending={view.isPending} error={view.error}/>
      {!view.error && view.data && <Facts data={{workspace,ownership:view.data.ownership,revision:view.data.revision,
        ...(view.data.displayName ? {displayName:view.data.displayName} : {})}}/>}
      {!view.error && administrator && view.data?.ownership==='managed' && view.data.policy &&
        <WorkspaceName key={[workspace,view.data.revision,view.data.policy].join('/')} workspace={workspace}
          revision={view.data.revision} policy={view.data.policy} name={view.data.displayName}/>}</>}
  </Panel>;
}
