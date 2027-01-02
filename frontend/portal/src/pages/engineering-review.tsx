import { useRef, useState } from 'react';
import { ApiError, digest, object, record, rows, sameId, text, uuid, type Request, type Row } from '../api';
import { useAction, useScope } from '../session';
import { Confirm, Facts, Feedback, Identifier, Panel } from '../ui';
import { acknowledged } from './data';

type RemoteReviewBinding = { repository: string; digest: string; diffDigest: string; reportDigest: string };
export type Selection = { workspace: string; task: string; run: string; revision: string; remote?: RemoteReviewBinding };
export function reviewed(changes: Row, publication: Row, selection: Selection) {
  const evidence = object(changes.evidence);
  const manifest = object(publication.manifest);
  const git = object(manifest?.git);
  if (!(evidence && manifest && git && digest(publication.digest) &&
    sameId(manifest.workspace, selection.workspace) && sameId(manifest.task, selection.task) &&
    sameId(manifest.run, selection.run) && sameId(evidence.run, selection.run) &&
    selection.revision && evidence.taskRevision === selection.revision && manifest.taskRevision === selection.revision &&
    digest(evidence.diffDigest) && evidence.diffDigest === manifest.diffDigest &&
    digest(changes.reportDigest) && changes.reportDigest === manifest.reportDigest &&
    text(git.repositoryKey) && text(git.baseCommit))) return false;

  const bases = object(evidence.baseRevisions);
  if (changes.remoteSource === undefined && !selection.remote) return bases?.[text(git.repositoryKey)] === git.baseCommit;
  const source = object(changes.remoteSource);
  if (!source || !bases || !uuid(source.repository) || !digest(source.sourceDigest) ||
      Object.keys(bases).length !== 1 || bases[source.repository.toLowerCase()] !== source.sourceDigest ||
      source.repositoryKey !== git.repositoryKey || !text(source.repositoryId) || source.repositoryId !== git.repositoryId ||
      !/^(?:[a-f0-9]{40}|[a-f0-9]{64})$/.test(text(source.commit)) || source.commit !== git.baseCommit ||
      !text(source.candidateReference) || source.candidateReference !== manifest.acceptedEvidence) return false;

  const expected = selection.remote;
  return !expected || (sameId(expected.repository, source.repository) && expected.digest === source.sourceDigest &&
    expected.diffDigest === evidence.diffDigest && expected.reportDigest === changes.reportDigest);
}
async function loadReview(request: Request, path: string, selection: Selection) {
  const [changes, publication] = await Promise.all([
    request(path + '/candidate/review', record), request(path + '/candidate/publication', record),
  ]);
  if (!reviewed(changes, publication, selection)) throw new ApiError(409, 'Review evidence changed or is incomplete. Reload the exact candidate.');
  return { changes, publication, seal: text(publication.digest) };
}
export function CandidateReview({ path, task, run, revision, remote }: {
  path: string; task: string; run: string; revision: string; remote?: RemoteReviewBinding;
}) {
  const { workspace } = useScope();
  const selection = { workspace, task, run, revision, remote };
  const review = useAction<Awaited<ReturnType<typeof loadReview>>>(false);
  const mutation = useAction<Row | null>(false);
  const [checked, setChecked] = useState(false);
  const [approval, setApproval] = useState('');
  const [consumed, setConsumed] = useState(false);
  const [publicationStarted, setPublicationStarted] = useState(false);
  const receipt = review.result;
  const error = review.error ?? mutation.error;
  const stopped = mutation.error instanceof ApiError &&
    ['BaseAdvanced', 'IssueChanged', 'IssueUnavailable'].includes(mutation.error.reasonCode ?? '');
  const recovery = useAction<Row | null>(false);
  const [prior, setPrior] = useState('');
  const diffRef = useRef<HTMLDetailsElement>(null);
  function refresh() {
    setChecked(false);
    setApproval('');
    setConsumed(false);
    mutation.clear();
    void review.run(request => loadReview(request, path, selection));
  }
  const binding = path + '/candidate/publication/';
  async function current(request: Request, expected: string) {
    const latest = await loadReview(request, path, selection);
    if (latest.seal !== expected) throw new ApiError(409, 'The exact manifest changed. Review the new evidence.');
  }
  function approve() {
    if (!checked || !receipt || approval || consumed) return;
    setConsumed(true);
    void mutation.run(async (request, signal) => {
      await current(request, receipt.seal);
      const result = await request(binding + receipt.seal + '/approve', acknowledged, { method: 'POST' });
      signal.throwIfAborted();
      setApproval(receipt.seal);
      return result;
    });
  }
  function publish() {
    if (!receipt || approval !== receipt.seal || publicationStarted) return;
    setApproval('');
    setPublicationStarted(true);
    setPrior(receipt.seal);
    void mutation.run(request => request(binding + receipt.seal + '/publish', acknowledged, { method: 'POST' }));
  }
  const diff = text(receipt?.changes.diff) || text(receipt?.changes.patch);
  const files = Array.isArray(receipt?.changes.changes) ? rows(receipt.changes.changes) : [];
  return <Panel title="Candidate review and draft publication">
    <p>Review the source changes, checks, and exact publication manifest. Approval records your decision. Publishing is a separate action.</p>
    <button type="button" onClick={refresh} disabled={review.busy || mutation.busy}>Load candidate and manifest</button>
    <Feedback error={error} pending={review.busy || mutation.busy}/>
    {receipt && <><details ref={diffRef} open><summary>Candidate changes and check evidence</summary>
      {diff && <pre className="diff" aria-label="Candidate diff">{diff.split('\n').map((line, index) =>
        <span className={line.startsWith('+') ? 'addition' : line.startsWith('-') ? 'deletion' : undefined} key={index}>{line || ' '}</span>)}</pre>}
      {files.map(file => <details key={text(file.path)}><summary>{text(file.path)}</summary><div className="grid diff">
        <div className="deletion"><h3>Before · {text(object(file.before)?.encoding) || 'file absent'}</h3><pre>{text(object(file.before)?.content)}</pre></div>
        <div className="addition"><h3>After · {text(object(file.after)?.encoding) || 'file absent'}</h3><pre>{text(object(file.after)?.content)}</pre></div>
      </div></details>)}
      <Facts data={receipt.changes} fields={Object.keys(receipt.changes).filter(key => !['changes','diff','patch'].includes(key))}/></details>
      <details open><summary>Exact publication manifest</summary><Identifier value={receipt.seal}/><Facts data={record(receipt.publication.manifest)}/></details>
      <div className="stack"><label className="checkbox"><input type="checkbox" checked={checked} onChange={event => setChecked(event.target.checked)} disabled={consumed}/>
        {' '}I reviewed this exact manifest and approve draft publication.</label>
        <div className="actions"><button type="button" className="primary" onClick={approve} disabled={!checked || consumed || mutation.busy || publicationStarted}>Approve exact manifest</button>
          <Confirm label="Publish approved draft" disabled={approval !== receipt.seal || mutation.busy || publicationStarted} action={publish}><p>Publish a draft for manifest <code>{receipt.seal}</code>.</p></Confirm></div></div>
    </>}
    {approval && <p role="status">Exact manifest approved. Publication is ready for a separate request.</p>}
    {publicationStarted && !stopped && <p role="status">{mutation.error ? 'Publication may be unresolved. Check for the existing draft before taking further action.' :
      mutation.busy ? 'Publication request in progress.' : 'Publication request completed. Review the authoritative receipt.'}</p>}
    {mutation.result && <Facts data={mutation.result}/>}
    <details open={publicationStarted || undefined}><summary>Reconcile an existing draft</summary>
      <form className="filters" onSubmit={event => {
        event.preventDefault();
        if (digest(prior)) void recovery.run(request => request(binding + prior + '/reconcile', acknowledged, { method: 'POST' }));
      }}>
        <label>Previously claimed manifest digest<input value={prior} onChange={event => setPrior(event.target.value)} maxLength={64} spellCheck={false}/></label>
        <button disabled={!digest(prior) || recovery.busy}>Check for existing draft</button>
      </form><Feedback error={recovery.error} pending={recovery.busy}/>{recovery.result && <Facts data={recovery.result}/>}
    </details>
  </Panel>;
}
