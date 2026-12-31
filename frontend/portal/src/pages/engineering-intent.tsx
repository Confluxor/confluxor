import { useId, useState } from 'react';
import { ApiError, digest, id, query, record, rows, runPath, sameId, uuid, version, type Decoder, type Row } from '../api';
import { useAction, useRead, useScope, useWorkspace } from '../session';
import { Confirm, Facts, Feedback, Refresh, Field } from '../ui';
import { ProviderReadinessNotice } from './provider-readiness';
import { CandidateReview } from './engineering-review';

type Imported = { task: string; revision: string; remoteBuildEligible?: boolean };
type Mode = 'Analyze' | 'Assist' | 'Build';
type Project = { id: string; name: string };
type Profile = Project & { revision: number; sourceKind?: 'remote-git' };
type IntentReceipt = Row & { task: string; run: string; taskRevision: string };
type SourceReceipt = { repository: string; digest: string };
type ExecutionStatus = { status: 'Applied' | 'AlreadyApplied' | 'Deferred'; state: string | null };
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
  });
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

function reviewVersion(value: unknown) {
  if (value === null) return null;
  const { encoding, content } = record(value);
  if ((encoding !== 'utf-8' && encoding !== 'utf-8-escaped' && encoding !== 'base64') || typeof content !== 'string') {
    throw new ApiError(0, 'The candidate file version could not be verified.');
  }
  return { encoding, content };
}

export function buildReview(value: unknown, intent: Pick<IntentReceipt, 'run' | 'taskRevision'>, source: Pick<SourceReceipt, 'repository' | 'digest'>) {
  const { evidence: rawEvidence, changes: rawChanges, reportDigest, deliveryCompleted } = record(value);
  const { run, taskRevision, baseRevisions, diffDigest, changedFiles, checks: rawChecks, outstandingRisks } = record(rawEvidence);
  const bases = Object.entries(record(baseRevisions));
  const [base] = bases;
  const changes = rows(rawChanges).map(({ path, before, after }) => {
    if (!validRevision(path) || (before === null && after === null)) {
      throw new ApiError(0, 'The candidate change could not be verified.');
    }
    return { path, before: reviewVersion(before), after: reviewVersion(after) };
  });
  const checks = rows(rawChecks).map(({ name, exitCode }) => {
    if (!validRevision(name) || exitCode !== 0) throw new ApiError(0, 'The candidate check evidence could not be verified.');
    return name;
  });
  if (!sameId(run, intent.run) || taskRevision !== intent.taskRevision ||
      bases.length !== 1 || !base || !sameId(base[0], source.repository) || base[1] !== source.digest ||
      !digest(diffDigest) || diffDigest !== diffDigest.toUpperCase() || !digest(reportDigest) ||
      !changes.length || changes.length > 32 || !Array.isArray(changedFiles) || changedFiles.length !== changes.length ||
      changes.some((change, index) => change.path !== changedFiles[index]) ||
      new Set(changes.map(change => change.path.toLowerCase())).size !== changes.length ||
      !checks.length || new Set(checks).size !== checks.length ||
      !Array.isArray(outstandingRisks) || outstandingRisks.some(risk => typeof risk !== 'string')) {
    throw new ApiError(0, 'The candidate could not be verified against the captured intent.');
  }
  return { diffDigest, reportDigest, checks, outstandingRisks, changes,
    deliveryAvailable: typeof deliveryCompleted === 'boolean', deliveryCompleted: deliveryCompleted === true };
}

function IntentBuild({ path, intent, source, remote, imported }: {
  path: string; intent: IntentReceipt; source: SourceReceipt; remote: boolean; imported: boolean;
}) {
  const { workspace } = useScope();
  const candidatePath = path + '/candidate';
  const decode: Decoder<ReturnType<typeof buildReview>> = value => buildReview(value, intent, source);
  const execution = useAction<ExecutionStatus>(false);
  const review = useAction<ReturnType<typeof buildReview>>(false);
  const delivery = useAction<boolean>(false);
  const [approval, setApproval] = useState('');
  const attempted = execution.busy || !!execution.result || !!execution.error;
  const busy = execution.busy || review.busy || delivery.busy;
  const candidate = review.result;
  const singleChange = candidate?.changes.length === 1 ? candidate.changes[0] : undefined;
  // The native window says when this setup never writes into the source folder.
  const applyOff = (window as { confluxorLocalApply?: string }).confluxorLocalApply === 'off';
  const canApply = !remote && !!candidate && !candidate.deliveryCompleted && approval === candidate.diffDigest && !busy && !delivery.result && !delivery.error;
  const refused = execution.error instanceof ApiError && execution.error.status === 422;
  const unavailable = (remote || refused) && review.error instanceof ApiError && review.error.status === 404;
  const buildName = remote ? 'remote Build' : 'local Build';

  function loadReview() {
    setApproval('');
    delivery.clear();
    void review.run(request => request(candidatePath, decode));
  }

  function execute() {
    if (busy || candidate || delivery.result) return;
    void execution.run(async (request, signal) => {
      try {
        return await request(path + '/execute', value => {
          const { status, state } = record(value);
          if ((status !== 'Applied' && status !== 'AlreadyApplied' && status !== 'Deferred') ||
              (state !== null && !validRevision(state))) {
            throw new ApiError(0, `The ${buildName} status could not be verified.`);
          }
          return { status, state };
        }, { method: 'POST' });
      } finally {
        if (!signal.aborted) loadReview();
      }
    });
  }

  function apply() {
    if (!canApply || !candidate) return;
    setApproval('');
    void delivery.run(async request => {
      try {
        const current = await request(candidatePath, decode);
        if (current.diffDigest !== candidate.diffDigest || current.reportDigest !== candidate.reportDigest) {
          throw new ApiError(409, 'The verified candidate changed. Reload and review the current candidate.');
        }
        if (current.deliveryCompleted) return true;
        return await request(candidatePath + '/' + candidate.diffDigest + '/apply', value => {
          if (value !== null) throw new ApiError(0, 'The local delivery acknowledgement could not be verified.');
          return true;
        }, { method: 'POST' }).catch(error => {
          if (error instanceof ApiError && (error.status === 0 || error.status === 503)) {
            throw new ApiError(error.status, 'Local apply could not be confirmed. Some changes may already be present.');
          }
          throw error;
        });
      } catch (error) {
        review.clear();
        throw error;
      }
    });
  }

  return <div className="flow">
    {!candidate && !delivery.result && !delivery.error &&
      <Confirm label={attempted ? `Retry ${buildName}` : remote ? 'Queue remote Build' : 'Execute local Build'} action={execute} disabled={busy}>
        {remote
          ? <p>Submit this Build against the sealed remote Git source. The worker runs it in the background under the configured execution authority.</p>
          : <p>Execute this Build against the sealed source with the configured execution authority. Review and local delivery are separate steps.</p>}
      </Confirm>}
    <Feedback error={candidate ? undefined : execution.error} pending={execution.busy}/>
    {execution.result && !candidate && <p role="status">{remote ? 'Remote Build request' : 'Local Build status'}: {execution.result.status}{execution.result.state && ` · ${execution.result.state}`}.</p>}
    {attempted && !delivery.result &&
      <button type="button" className={candidate ? 'quiet' : undefined} onClick={loadReview} disabled={busy}>Refresh {remote ? 'remote' : 'local'} candidate</button>}
    <Feedback error={unavailable ? undefined : review.error} pending={review.busy}
      empty={!unavailable ? undefined : refused ? 'No candidate was produced for this Build.'
        : 'A verified remote candidate is unavailable for this intent. Refresh to check again.'}/>
    {candidate && <div className="flow">
      <h3>Verified {buildName} candidate</h3>
      <Facts data={{ candidateDigest: candidate.diffDigest, reportDigest: candidate.reportDigest }}/>
      <h4>Passing checks</h4>
      <ul>{candidate.checks.map(name => <li key={name}>{name}</li>)}</ul>
      {candidate.outstandingRisks.length > 0 &&
        <Facts data={{ outstandingRisks: candidate.outstandingRisks }}/>}
      {candidate.changes.map(file => <details key={file.path} open={candidate.changes.length === 1}>
        <summary>{!file.before && 'Create · '}{!file.after && 'Delete · '}{file.path}</summary>
        <div className="grid diff">
          {file.before && <div className="deletion"><h4>Before · {file.before.encoding}</h4><pre>{file.before.content}</pre></div>}
          {file.after && <div className="addition"><h4>After · {file.after.encoding}</h4><pre>{file.after.content}</pre></div>}
        </div>
      </details>)}
      {!remote && applyOff && <p className="meta">This setup does not apply changes to your folder.</p>}
      {!remote && !applyOff && !delivery.result && !candidate.deliveryCompleted && <>
        <label>Type the complete candidate digest to approve local apply
          <input className="narrow" value={approval} onChange={event => setApproval(event.target.value)}
            maxLength={64} autoComplete="off" spellCheck={false} disabled={busy}/>
        </label>
        <Confirm label="Apply exact local candidate" disabled={!canApply} action={apply}>
          {singleChange
            ? <p>Apply the reviewed change to <code>{singleChange.path}</code> in the registered source directory.</p>
            : <><p>Apply all {candidate.changes.length} reviewed file changes in the registered source directory.</p>
              <p>Changes are applied and recovered file by file. An interruption may leave some changes in place.</p></>}
          <Facts data={{ candidateDigest: candidate.diffDigest }}/>
        </Confirm>
      </>}
      {remote && !imported && <CandidateReview path={runPath(workspace, intent.task, intent.run)}
        task={intent.task} run={intent.run} revision={intent.taskRevision}
        remote={{ ...source, diffDigest: candidate.diffDigest, reportDigest: candidate.reportDigest }}/>}
    </div>}
    <Feedback error={delivery.error} pending={delivery.busy}/>
    {delivery.error && <p>Refresh and review the current candidate, then confirm its complete digest to retry this operation.</p>}
    {(delivery.result || candidate?.deliveryCompleted) && <p role="status">The exact reviewed candidate was applied to the local source directory.</p>}
  </div>;
}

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
  // Practice mode mocks the provider: any wording is accepted and the fixed sample request is what gets sent.
  const samplePrompt = imported ? undefined : (window as { confluxorPracticeSample?: string }).confluxorPracticeSample;
  const sample = !!samplePrompt;
  const [mode, setMode] = useState<Mode>(sample ? 'Build' : 'Analyze');
  const [prompt, setPrompt] = useState('');
  const [supersedes, setSupersedes] = useState('');
  const action = useAction<IntentReceipt>(false);
  const source = useAction<SourceReceipt>(false);
  const [accepted, setAccepted] = useState<{ operation: string; remote: boolean }>();
  const localConsole = ['127.0.0.1', 'localhost', '[::1]'].includes(window.location.hostname);
  const localSource = localConsole && accepted && !accepted.remote;
  const build = action.result?.mode === 'Build';
  const directBuild = !imported && build;
  const remoteBuild = build && accepted?.remote === true && (!imported || imported.remoteBuildEligible === true);
  const executable = directBuild || remoteBuild;
  const acquireLabel = remoteBuild
    ? source.error ? 'Retry remote Git source acquisition' : 'Acquire registered remote Git source'
    : 'Capture registered local source';
  const intentPath = accepted && base + '/engineering/intents/' + accepted.operation;
  const onlyProject = sample && !projectId && projects.data?.entries.length === 1 ? projects.data.entries[0] : undefined;
  const project = projects.error ? undefined : onlyProject ?? projects.data?.entries.find(row => row.id === projectId);
  const profiles = useChoices<Profile>(project ? base + '/projects/' + project.id + '/profiles' : null, 'profiles', profilePages, row => {
    if (!version(row.revision) || row.revision === 0) throw new ApiError(0, 'The code profile revision could not be verified.');
    return { ...choice(row), revision: row.revision, sourceKind: row.sourceKind === 'remote-git' ? 'remote-git' : undefined };
  });
  const profile = profiles.error ? undefined : profiles.data?.entries.find(row =>
    profileKey ? selectionKey(row) === profileKey : sample && row.name === 'practice');
  const validPrompt = !!prompt.trim() && !prompt.includes('\0') && !/[\uD800-\uDFFF]/u.test(prompt) &&
    new TextEncoder().encode(prompt).byteLength <= promptLimit;
  const validSource = imported ? uuid(imported.task) && validRevision(imported.revision) : validPrompt;
  const predecessor = imported && mode === 'Build' ? supersedes.trim() : '';
  const command = project && profile && validSource && (!predecessor || uuid(predecessor)) ? {
    project: project.id, profile: profile.id, profileRevision: profile.revision, mode,
    ...(predecessor ? { supersedes: id(predecessor) } : {}),
    ...(imported ? { importedTask: id(imported.task), expectedTaskRevision: imported.revision } : { prompt: samplePrompt ?? prompt }),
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
        const { project, profile, profileRevision, task, taskRevision, run, mode, state, supersedes: previous } = record(raw);
        if (!uuid(project) || !sameId(project, command.project) || !uuid(profile) || !sameId(profile, command.profile) ||
            profileRevision !== command.profileRevision ||
            !uuid(task) || !validRevision(taskRevision) || !uuid(run) || mode !== command.mode || state !== provisionalState ||
            (predecessor ? !uuid(previous) || !sameId(previous, predecessor) : previous !== undefined) ||
            (imported && (!sameId(task, imported.task) || taskRevision !== imported.revision))) {
          throw new ApiError(0, 'The intent receipt could not be verified against the request.');
        }
        return { project, profile, profileRevision, task, taskRevision, run, mode, state };
      }, { method: 'POST', body: { operation, ...command } });
      signal.throwIfAborted();
      pending.delete(key);
      setAccepted({ operation, remote: profile?.sourceKind === 'remote-git' });
      return receipt;
    });
  }

  return <div className="flow">
    <ProviderReadinessNotice workspace={scope.workspace}/>
    <fieldset className="stack form" disabled={disabled}>
      <legend>Provisional engineering intent</legend>
      {imported ? <p>Use the displayed source revision <code>{imported.revision}</code>.</p> :
        <Field label="Engineering prompt" error={validSource ? undefined : 'Enter a prompt of up to 8,192 UTF-8 bytes without null characters.'}>
          <textarea value={prompt} onChange={event => setPrompt(event.target.value)} maxLength={promptLimit} required
          placeholder="Describe the change you want"/>
        </Field>}
      {sample && <p className="meta">Practice run: write anything. No model reads it, and the result is always the same fixed
        sample change.</p>}
      {!validSource && imported && <Feedback empty="The source revision is unavailable."/>}
      <div className="filters">
        <label>Project<select aria-label="Project" style={{ maxWidth: '100%' }} value={project?.id ?? ''} disabled={!projects.data || !!projects.error || projects.isFetching}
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
              <option key={selectionKey(row)} value={selectionKey(row)}>{row.name}{row.sourceKind && ' · remote Git'} · revision {row.revision} · {row.id}</option>)}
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
      {imported && mode === 'Build' && <label>Predecessor run ID (required for a successor)
        <input value={supersedes} onChange={event => setSupersedes(event.target.value)} maxLength={36}/>
      </label>}
      <div className="actions"><Confirm label={retry ? 'Retry intent request' : 'Record provisional intent'} disabled={!canSubmit} action={submit}>
        <p>Record a {mode} intent for {project?.name} using {profile?.name}, revision {profile?.revision}. Execution awaits source and authority.</p>
      </Confirm></div>
    </fieldset>
    <Feedback error={action.error} pending={action.busy}/>
    {action.error && retry && <p>Retry the same request to recover its receipt.</p>}
    {action.result && <>{(!executable || !source.result) &&
      <p role="status">Provisional intent recorded. Awaiting source and authority. No jobs were scheduled.</p>}
      <Facts data={action.result} fields={['state', 'mode', 'profileRevision', 'project', 'profile', 'task', 'taskRevision', 'run']}/>
      {(localSource || remoteBuild) && intentPath && !source.result &&
        <Confirm label={acquireLabel}
        disabled={source.busy} action={() => {
          const run = action.result?.run;
          if (!uuid(run)) return;
          void source.run(request => request(intentPath + '/source', raw => {
            const { run: capturedRun, repository, digest, state } = record(raw);
            if (!sameId(capturedRun, run) || !uuid(repository) || typeof digest !== 'string' ||
                !/^[a-f0-9]{64}$/.test(digest) || state !== 'AwaitingExecutionAuthority')
              throw new ApiError(0, 'The source receipt could not be verified.');
            return { repository, digest };
          }, { method: 'POST' }));
        }}>
          {remoteBuild
            ? <p>Acquire the commit and source files bound to this code profile revision. Execution requires a separate request.</p>
            : <p>Capture the approved source files without changing the original directory. Execution still awaits authority.</p>}
        </Confirm>}
      <Feedback error={source.error} pending={source.busy}/>
      {source.result && <><p role="status">{remoteBuild ? 'Remote Git source acquired and sealed for this Build.'
        : directBuild ? 'Source captured and sealed for this local Build.' : 'Source captured. Awaiting execution authority.'}</p>
        <Facts data={source.result}/>
        {executable && intentPath && <IntentBuild path={intentPath} intent={action.result} source={source.result}
          remote={remoteBuild} imported={!!imported}/>}
      </>}
    </>}
  </div>;
}
