import { useState, type ReactNode } from 'react';

type Request = { workspace: string; project: string; write?: string[]; check?: string; image?: string };
type Folder = { folder: string; files: string[] };
type Draft = Folder & { write: string[]; check: string; image: string };
type Handler<T, R> = { postMessage: (request: T) => Promise<R> };
// The native window provides these handlers only for a rehearsal profile that has no engineering setup.
const handlers = () => (window as unknown as {
  webkit?: { messageHandlers?: { confluxorPractice?: Handler<Request, unknown>; confluxorFolder?: Handler<null, Folder> } };
}).webkit?.messageHandlers;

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
    <div className="actions pair">
      {native && <button type="button" className="primary" disabled={busy} onClick={() => void start()}>Set up a practice run</button>}
      {picker && <button type="button" disabled={busy} onClick={() => void choose()}>Use my own folder</button>}
      {children}
    </div>
    {folder && <form className="stack" onSubmit={event => { event.preventDefault(); void start({ write: chosen, check, image }); }}>
      <p>Folder: <code>{folder.folder}</code></p>
      {folder.files.length === 0
        ? <p role="alert">No code files were found under src in this folder.</p>
        : <fieldset>
          <legend>Files Confluxor may propose changes to (up to 32, {chosen.length} chosen)</legend>
          {folder.files.map(path => <label key={path}>
            <input type="checkbox" checked={chosen.includes(path)} disabled={!chosen.includes(path) && chosen.length === 32}
              onChange={event => setWrite(event.target.checked ? [...write, path] : write.filter(item => item !== path))} /> {path}
          </label>)}
        </fieldset>}
      <label>Check command
        <input value={check} required maxLength={1000} placeholder="test -f src/main.py" onChange={event => setCheck(event.target.value)} />
      </label>
      <p className="meta">A command that succeeds when your code still works, usually your test command. It is tried once before
        setup. The default image has no language tools.</p>
      <label>Container image for the check (optional)
        <input value={image} maxLength={300} placeholder="name@sha256:…  (empty uses a basic Debian image without language tools)"
          onChange={event => setImage(event.target.value)} />
      </label>
      <p>The check runs in an isolated container with no network. A practice run adds one comment line to a proposed copy and never writes into your folder.</p>
      {failure && <p className="notice error" role="alert">Setup did not finish: {failure}</p>}
      <div className="actions">
        <button type="submit" className="primary" disabled={busy || chosen.length === 0}>Set up with my folder</button>
      </div>
    </form>}
    {state === 'restarting' && <p role="status">Restarting Confluxor. This window will open again.</p>}
    {state === 'refused' && <p role="status">Practice setup did not start. Nothing was changed.</p>}
  </>;
}
