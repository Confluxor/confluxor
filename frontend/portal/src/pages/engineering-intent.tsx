import { useId, useState } from 'react';
import { ApiError, id, query, record, rows, sameId, uuid, version, type Row } from '../api';
import { useAction, useRead, useScope, useWorkspace } from '../session';
import { Confirm, Facts, Feedback, Refresh } from '../ui';

type Imported = { task: string; revision: string };
type Mode = 'Analyze' | 'Assist' | 'Build';
type Project = { id: string; name: string };
type Profile = Project & { revision: number };
const provisionalState = 'AwaitingSourceAndAuthority';
const modes: Mode[] = ['Analyze', 'Assist', 'Build'];
const limit = 25;
const promptLimit = 8192;
// Keep unacknowledged operations retryable through navigation in this authenticated scope.
const pendingOperations = new WeakMap<ReturnType<typeof useScope>, Map<string, string>>();

function choice(row: Row): Project {
  if (!uuid(row.id) || typeof row.name !== 'string' || row.name.length < 1 || row.name.length > 120 ||
      /^\p{White_Space}|\p{White_Space}$|\p{Cc}/u.test(row.name)) {
    throw new ApiError(0, 'The selection could not be verified.');
  }
  return { id: id(row.id), name: row.name };
}

function useChoices<T extends Project>(path: string | null, field: 'projects' | 'profiles', cursors: string[], decode: (row: Row) => T) {
  const cursor = cursors.at(-1);
  return useRead(path && path + query({ limit, after: cursor }), value => {
    const page = record(value);
    const entries = rows(page[field]).map(decode);
    if (entries.length > limit || entries.some((entry, index) => entry.id <= (entries[index - 1]?.id ?? cursor ?? '')) ||
        (page.after !== null && (entries.length !== limit || !sameId(page.after, entries.at(-1)?.id)))) {
      throw new ApiError(0, 'The selection page could not be verified.');
    }
    return { entries, after: uuid(page.after) ? id(page.after) : undefined };
  }, { refetchOnMount: 'always' });
}

function ChoicePages({ label, cursors, after, move }: {
  label: string; cursors: string[]; after?: string; move: (next: string[]) => void;
}) {
  if (!after && !cursors.length) return null;
  return <div className="actions">
    <button type="button" disabled={!cursors.length} onClick={() => move(cursors.slice(0, -1))}>Previous {label} page</button>
    <button type="button" disabled={!after} onClick={() => { if (after) move([...cursors, after]); }}>Next {label} page</button>
  </div>;
}

const selectionKey = (profile: Profile) => `${profile.id}:${profile.revision}`;
const validRevision = (value: unknown): value is string =>
  typeof value === 'string' && value.length > 0 && value.length <= 256 && !/\p{Cc}/u.test(value);

export function EngineeringIntent({ principal, imported, available }: {
  principal: string; imported?: Imported; available?: boolean;
}) {
  const scope = useScope();
  const base = useWorkspace();
  const [open, setOpen] = useState(false);
  const [projectPages, setProjectPages] = useState<string[]>([]);
  const section = useId();
  const projects = useChoices(open || available === undefined ? base + '/projects' : null, 'projects', projectPages, row => {
    if (!sameId(row.workspace, scope.workspace) || !uuid(row.owner) ||
        !(row.visibility === 'shared' || row.visibility === 'personal' && sameId(row.owner, principal))) {
      throw new ApiError(0, 'The project could not be verified in this workspace.');
    }
    return choice(row);
  });
  if (!open && !(available ?? (!projects.error && !!projects.data?.entries.length))) return null;

  return <div className="panel">
    <button type="button" aria-expanded={open} aria-controls={section} onClick={() => {
      if (open) setProjectPages([]);
      setOpen(!open);
    }}>
      {imported ? 'Project intent for this task' : 'Project intent from a prompt'}
    </button>
    <div id={section} hidden={!open}>{open && <IntentForm imported={imported}
      projects={projects} projectPages={projectPages} setProjectPages={setProjectPages}/>}</div>
  </div>;
}

function IntentForm({ imported, projects, projectPages, setProjectPages }: {
  imported?: Imported; projects: ReturnType<typeof useChoices<Project>>; projectPages: string[];
  setProjectPages: (cursors: string[]) => void;
}) {
  const scope = useScope();
  const base = useWorkspace();
  const [profilePages, setProfilePages] = useState<string[]>([]);
  const [projectId, setProjectId] = useState('');
  const [profileKey, setProfileKey] = useState('');
  const [mode, setMode] = useState<Mode>('Analyze');
  const [prompt, setPrompt] = useState('');
  const action = useAction<Row>(false);
  const source = useAction<Row>(false);
  const [acceptedOperation, setAcceptedOperation] = useState<string>();
  const localConsole = ['127.0.0.1', 'localhost', '[::1]'].includes(window.location.hostname);
  const project = projects.error ? undefined : projects.data?.entries.find(row => row.id === projectId);
  const profiles = useChoices(project ? base + '/projects/' + project.id + '/profiles' : null, 'profiles', profilePages, row => {
    if (!version(row.revision) || row.revision === 0) throw new ApiError(0, 'The code profile revision could not be verified.');
    return { ...choice(row), revision: row.revision };
  });
  const profile = profiles.error ? undefined : profiles.data?.entries.find(row => selectionKey(row) === profileKey);
  const validPrompt = !!prompt.trim() && !prompt.includes('\0') && !/[\uD800-\uDFFF]/u.test(prompt) &&
    new TextEncoder().encode(prompt).byteLength <= promptLimit;
  const validSource = imported ? uuid(imported.task) && validRevision(imported.revision) : validPrompt;
  const command = project && profile && validSource ? {
    project: project.id, profile: profile.id, profileRevision: profile.revision, mode,
    ...(imported ? { importedTask: id(imported.task), expectedTaskRevision: imported.revision } : { prompt }),
  } : undefined;
  const key = JSON.stringify(command);
  const retry = key !== undefined && pendingOperations.get(scope)?.has(key);
  const disabled = action.busy || !!action.result;
  const canSubmit = !!command && !disabled && !projects.isFetching && !profiles.isFetching;

  function selectProject(next: string) {
    setProjectId(next);
    setProfilePages([]);
    setProfileKey('');
  }

  function submit() {
    if (!command || !key || !canSubmit || scope.signal.aborted) return;
    const pending = pendingOperations.get(scope) ?? new Map<string, string>();
    const operation = pending.get(key) ?? crypto.randomUUID();
    pending.set(key, operation);
    pendingOperations.set(scope, pending);
    void action.run(async (request, signal) => {
      const receipt = await request(base + '/engineering/intents', raw => {
        const { project, profile, profileRevision, task, taskRevision, run, mode, state } = record(raw);
        if (!uuid(project) || !sameId(project, command.project) || !uuid(profile) || !sameId(profile, command.profile) ||
            profileRevision !== command.profileRevision ||
            !uuid(task) || !validRevision(taskRevision) || !uuid(run) || mode !== command.mode || state !== provisionalState ||
            (imported && (!sameId(task, imported.task) || taskRevision !== imported.revision))) {
          throw new ApiError(0, 'The intent receipt could not be verified against the request.');
        }
        return { project, profile, profileRevision, task, taskRevision, run, mode, state };
      }, { method: 'POST', body: { operation, ...command } });
      signal.throwIfAborted();
      pending.delete(key);
      setAcceptedOperation(operation);
      return receipt;
    });
  }

  return <>
    <fieldset className="stack narrow" style={{ minWidth: 0 }} disabled={disabled}>
      <legend>Provisional engineering intent</legend>
      {imported ? <p>Use the displayed source revision <code>{imported.revision}</code>.</p> :
        <label>Engineering prompt<textarea value={prompt} onChange={event => setPrompt(event.target.value)} maxLength={promptLimit} required/></label>}
      {!validSource && (imported || !!prompt) && <Feedback empty={imported ? 'The source revision is unavailable.' : 'Enter a prompt of up to 8,192 UTF-8 bytes without null characters.'}/>}
      <div className="filters">
        <label>Project<select style={{ maxWidth: '100%' }} value={project?.id ?? ''} disabled={!projects.data || !!projects.error || projects.isFetching}
          onChange={event => selectProject(event.target.value)}>
          <option value="">Choose a project</option>
          {projects.data && !projects.error && projects.data.entries.map(row =>
            <option key={row.id} value={row.id}>{row.name} · {row.id}</option>)}
        </select></label><Refresh query={projects}>Refresh projects</Refresh>
      </div>
      <Feedback error={projects.error} pending={projects.isPending} empty={projects.data?.entries.length === 0 ? 'No visible projects.' : undefined}/>
      <ChoicePages label="project" cursors={projectPages} after={projects.error ? undefined : projects.data?.after}
        move={next => { setProjectPages(next); selectProject(''); }}/>
      {project && <>
        <div className="filters">
          <label>Code profile revision<select style={{ maxWidth: '100%' }} value={profile ? selectionKey(profile) : ''} disabled={!profiles.data || !!profiles.error || profiles.isFetching}
            onChange={event => setProfileKey(event.target.value)}>
            <option value="">Choose a code profile revision</option>
            {profiles.data && !profiles.error && profiles.data.entries.map(row =>
              <option key={selectionKey(row)} value={selectionKey(row)}>{row.name} · revision {row.revision} · {row.id}</option>)}
          </select></label><Refresh query={profiles}>Refresh code profiles</Refresh>
        </div>
        <Feedback error={profiles.error} pending={profiles.isPending} empty={profiles.data?.entries.length === 0 ? 'No code profiles for this project.' : undefined}/>
        {profileKey && !profile && profiles.data && !profiles.error && <p role="status">The selected profile revision is unavailable. Choose a current revision.</p>}
        <ChoicePages label="code profile" cursors={profilePages} after={profiles.error ? undefined : profiles.data?.after}
          move={next => { setProfilePages(next); setProfileKey(''); }}/>
      </>}
      <label>Intent mode<select value={mode} onChange={event => {
        const next = modes.find(candidate => candidate === event.target.value);
        if (next) setMode(next);
      }}>{modes.map(value => <option key={value}>{value}</option>)}</select></label>
      <div className="actions"><Confirm label={retry ? 'Retry intent request' : 'Record provisional intent'} disabled={!canSubmit} action={submit}>
        <p>Record a {mode} intent for {project?.name} using {profile?.name}, revision {profile?.revision}. Execution awaits source and authority.</p>
      </Confirm></div>
    </fieldset>
    <Feedback error={action.error} pending={action.busy}/>
    {action.error && retry && <p>Retry the same request to recover its receipt.</p>}
    {action.result && <><p role="status">Provisional intent recorded. Awaiting source and authority. No jobs were scheduled.</p>
      <Facts data={action.result}/>
      {localConsole && acceptedOperation && !source.result && <Confirm label="Capture registered local source"
        disabled={source.busy} action={() => {
          const run = action.result?.run;
          if (!uuid(run)) return;
          void source.run(request => request(base + '/engineering/intents/' + acceptedOperation + '/source', raw => {
            const { run: capturedRun, repository, digest, state } = record(raw);
            if (!sameId(capturedRun, run) || !uuid(repository) || typeof digest !== 'string' ||
                !/^[a-f0-9]{64}$/.test(digest) || state !== 'AwaitingExecutionAuthority')
              throw new ApiError(0, 'The source receipt could not be verified.');
            return { repository, digest };
          }, { method: 'POST' }));
        }}><p>Capture the approved source files without changing the original directory. Execution still awaits authority.</p></Confirm>}
      <Feedback error={source.error} pending={source.busy}/>
      {source.result && <><p role="status">Source captured. Awaiting execution authority.</p><Facts data={source.result}/></>}
    </>}
  </>;
}
