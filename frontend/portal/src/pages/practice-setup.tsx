import { useState, type ReactNode } from 'react';
import { Field } from '../ui';

type Request = { workspace: string; project: string; write?: string[]; check?: string; image?: string };
type Folder = { folder: string; files: string[] };
type Draft = Folder & { write: string[]; check: string; image: string };
type Handler<T, R> = { postMessage: (request: T) => Promise<R> };
// The native window provides these handlers only for a rehearsal profile that has no engineering setup.
const handlers = () => (window as unknown as {
  webkit?: { messageHandlers?: { confluxorPractice?: Handler<Request, unknown>; confluxorFolder?: Handler<null, Folder> } };
}).webkit?.messageHandlers;

const limit = 32;
type Choice = { chosen: string[]; change: (paths: string[]) => void };
function Box({ name, text, paths, chosen, change }: Choice & { name: string; text: string; paths: string[] }) {
  const selected = paths.filter(path => chosen.includes(path)).length;
  const all = selected === paths.length;
  const others = chosen.filter(path => !paths.includes(path));
  return <label className="checkbox">
    <input type="checkbox" aria-label={name} checked={all} disabled={!all && others.length + paths.length > limit}
      ref={box => { if (box) box.indeterminate = selected > 0 && !all; }}
      onChange={() => change(all ? others : [...others, ...paths])}/> {text}
  </label>;
}
// One level of the tree: the folders under "prefix" first, then its files.
function Level({ prefix, files, chosen, change }: Choice & { prefix: string; files: string[] }) {
  const [closed, setClosed] = useState<string[]>([]);
  const names = files.map(path => path.slice(prefix.length));
  const folders = [...new Set(names.filter(name => name.includes('/')).map(name => name.slice(0, name.indexOf('/'))))];
  return <ul className="tree">
    {folders.map(folder => {
      const path = prefix + folder;
      const inside = files.filter(file => file.startsWith(path + '/'));
      const open = !closed.includes(path);
      return <li key={path}>
        <div className="tree-row">
          <button type="button" className="quiet compact" aria-expanded={open} aria-label={`${open ? 'Collapse' : 'Expand'} ${path}`}
            onClick={() => setClosed(open ? [...closed, path] : closed.filter(item => item !== path))}>{open ? '▾' : '▸'}</button>
          <Box name={path} text={folder} paths={inside} chosen={chosen} change={change}/>
        </div>
        {open && <Level prefix={path + '/'} files={inside} chosen={chosen} change={change}/>}
      </li>;
    })}
    {files.filter(file => !file.slice(prefix.length).includes('/')).map(path => <li key={path} className="tree-file">
      <Box name={path} text={path.slice(prefix.length)} paths={[path]} chosen={chosen} change={change}/>
    </li>)}
  </ul>;
}
function FileTree({ files, chosen, change }: Choice & { files: string[] }) {
  return <>
    <Box name="All files" text="All files" paths={files} chosen={chosen} change={change}/>
    <Level prefix="" files={files} chosen={chosen} change={change}/>
    {files.length > limit && <p className="meta">More than 32 files cannot be chosen at once. Choose files or smaller folders.</p>}
  </>;
}

export function PracticeSetup({ workspace, project, children }: { workspace: string; project?: string; children: ReactNode }) {
  const [state, setState] = useState<'idle' | 'asking' | 'restarting' | 'refused'>('idle');
  // After a failed attempt the window hands back what was entered, so it can be corrected.
  const [draft] = useState(() => (window as { confluxorSetupDraft?: Draft }).confluxorSetupDraft);
  const [folder, setFolder] = useState<Folder | undefined>(draft && { folder: draft.folder, files: draft.files });
  const [write, setWrite] = useState<string[]>(draft?.write ?? []);
  const [check, setCheck] = useState(draft?.check ?? '');
  const [image, setImage] = useState(draft?.image ?? '');
  const native = project ? handlers()?.confluxorPractice : undefined;
  const picker = native ? handlers()?.confluxorFolder : undefined;
  const failure = (window as { confluxorSetupError?: string }).confluxorSetupError;
  const busy = state === 'asking' || state === 'restarting';
  const chosen = write.filter(path => folder?.files.includes(path));
  const [submitted, setSubmitted] = useState(false);
  const missing = check.trim() ? undefined : 'Write the command that checks the change.';
  // The host tried the command; its answer belongs to that command only.
  const failed = failure?.startsWith('The check command failed') && check === draft?.check ? failure : undefined;
  // The same shape the host accepts, so a wrong value is told before the restart.
  const imageError = !image.trim() || /^(?!-)\S+@sha256:[0-9a-f]{64}$/.test(image.trim()) ? undefined
    : 'Name the image by digest, like name@sha256: followed by 64 characters, or leave this empty.';

  async function start(own?: Pick<Request, 'write' | 'check' | 'image'>) {
    setState('asking');
    try {
      await native!.postMessage({ workspace, project: project!, ...own });
      setState('restarting');
    } catch {
      setState('refused');
    }
  }
  async function choose() {
    try {
      setFolder(await picker!.postMessage(null));
    } catch {
      setFolder(undefined);
    }
  }
  return <>
    {failure && !folder && <p className="notice error" role="alert">Setup did not finish: {failure}</p>}
    {native && <p>You can try Confluxor first with a practice run: offline and free, on a built-in sample repository or on your own folder. No provider is connected.</p>}
    {project && !native && <>
      <p>A practice run tries Confluxor offline and free. This installation cannot start one. It needs Docker and a separate
        practice installation, made in Terminal from the Confluxor folder:</p>
      <pre aria-label="Practice installation commands">{['prepare --rehearsal', 'start --engineering-setup', 'portal']
        .map(step => `host/ConfluxorHost local --profile practice ${step}`).join('\n')}</pre>
    </>}
    <div className="actions pair">
      {native && <button type="button" className="primary" disabled={busy} onClick={() => void start()}>Set up a practice run</button>}
      {picker && <button type="button" disabled={busy} onClick={() => void choose()}>Use my own folder</button>}
      {children}
    </div>
    {folder && <form className="stack form" noValidate onSubmit={event => {
      event.preventDefault();
      setSubmitted(true);
      const wrong = missing ? 'check' : imageError ? 'image' : undefined;
      if (wrong) (event.currentTarget.elements.namedItem(wrong) as HTMLInputElement).focus();
      if (!missing && !imageError) void start({ write: chosen, check, image: image.trim() });
    }}>
      <p>Folder: <code>{folder.folder}</code></p>
      {folder.files.length === 0
        ? <p role="alert">No code files were found under src in this folder.</p>
        : <fieldset>
          <legend>Files Confluxor may propose changes to (up to 32, {chosen.length} chosen)</legend>
          <FileTree files={folder.files} chosen={chosen} change={setWrite}/>
        </fieldset>}
      <Field label="Check command" error={missing ?? failed} force={submitted || !!failed}>
        <input name="check" value={check} maxLength={1000} placeholder="test -f src/main.py" onChange={event => setCheck(event.target.value)} />
      </Field>
      <p className="meta">A command that succeeds when your code still works, usually your test command. It is tried once before
        setup. The default image has no language tools.</p>
      <Field label="Container image for the check (optional)" error={imageError} force={submitted}>
        <input name="image" value={image} maxLength={300} placeholder="name@sha256:…  (empty uses a basic Debian image without language tools)"
          onChange={event => setImage(event.target.value)} />
      </Field>
      <p>The check runs in an isolated container with no network. A practice run adds one comment line to a proposed copy and never writes into your folder.</p>
      {failure && !failure.startsWith('The check command failed') &&
        <p className="notice error" role="alert">Setup did not finish: {failure}</p>}
      <div className="actions">
        <button type="submit" className="primary" disabled={busy || chosen.length === 0}>Set up with my folder</button>
      </div>
    </form>}
    {state === 'restarting' && <p role="status">Restarting Confluxor. This window will open again.</p>}
    {state === 'refused' && <p role="status">Practice setup did not start. Nothing was changed.</p>}
  </>;
}
