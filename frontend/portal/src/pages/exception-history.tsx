import { useEffect, useRef, useState } from 'react';
import { ApiError, record, rows, sameId, scopedRequest, utcTimestamp, uuid, workspacePath } from '../api';
import { ownerRegistrationAvailable, signIn, type OwnerAction } from '../auth';
import { useScope } from '../session';
import { Feedback, OwnerRedirectWarning, Panel, Table } from '../ui';
import { downloadGovernancePage } from './governance-download';

const actions = new Set(['Preview', 'Activate', 'Use', 'Request', 'Restore', 'Reconcile']);
const outcomes = new Set(['Allowed', 'Denied', 'Exceptional', 'Expired', 'Restored', 'Unconfirmed', 'Resolved', 'Reconciled']);
const source = 'retained-exception-decisions';
const invalid = () => new ApiError(0, 'Exception history could not be verified.');

export function exceptionHistory(raw: unknown, workspace: string, grant: string) {
  const page = record(raw);
  const entries = rows(page.rows);
  if (!sameId(page.workspace, workspace) || !sameId(page.grant, grant) || page.source !== source || entries.length > 25 ||
      !(page.nextAfter === null || (entries.length === 25 && typeof page.nextAfter === 'string' &&
        /^[0-9]{1,19}\.[01]\.[a-f0-9]{32}\.[0-9]{1,19}$/.test(page.nextAfter)))) throw invalid();
  const decisions = entries.map(({ request, action, outcome, at, expiresAt }) => {
    if (!uuid(request) || typeof action !== 'string' || !actions.has(action) ||
        typeof outcome !== 'string' || !outcomes.has(outcome) || !utcTimestamp(at) || !utcTimestamp(expiresAt)) throw invalid();
    return { request, action, outcome, at, expiresAt };
  });
  return { workspace, grant, rows: decisions, source, nextAfter: page.nextAfter };
}

export function ExceptionHistory({ workspace, resume }: {
  workspace: string; resume?: Extract<OwnerAction, { purpose: 'exception' }>;
}) {
  const { signal: lifetime } = useScope();
  const [available, setAvailable] = useState<boolean | null>(resume ? false : null);
  const [grant, setGrant] = useState(resume?.grant ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<Error>();
  const [page, setPage] = useState<ReturnType<typeof exceptionHistory>>();
  const active = useRef<AbortController | null>(null);

  useEffect(() => {
    if (resume) return () => active.current?.abort();
    const controller = new AbortController();
    const signal = AbortSignal.any([controller.signal, lifetime]);
    void ownerRegistrationAvailable(signal, 'exception').then(native => {
      if (!signal.aborted) setAvailable(native);
    }).catch(() => undefined);
    return () => { controller.abort(); active.current?.abort(); };
  }, [lifetime, resume]);
  // Continue the exact read whose owner redirect just completed, using its one-use proof.
  useEffect(() => { if (resume) void load(resume.after); }, []);

  async function load(after?: string) {
    const selected = grant.trim().toLowerCase();
    if (!uuid(selected) || active.current || lifetime.aborted) return;
    const controller = new AbortController();
    active.current = controller;
    const signal = AbortSignal.any([controller.signal, lifetime]);
    setBusy(true);
    setPage(undefined);
    setError(undefined);
    let revoke: (() => Promise<void>) | undefined;
    try {
      const proof = await signIn(signal, 'exception', available === true, undefined,
        { purpose: 'exception', workspace, grant: selected, after });
      if (!proof) return;
      revoke = proof.revoke;
      const request = scopedRequest(proof.secret, signal, () => undefined);
      const path = workspacePath(workspace) + '/governance/exception-history/' + selected +
        (after ? '?after=' + encodeURIComponent(after) : '');
      const result = await request(path, value => exceptionHistory(value, workspace, selected));
      if (!signal.aborted) setPage(result);
    } catch (reason) {
      if (!signal.aborted) setError(reason instanceof Error ? reason : invalid());
    } finally {
      void revoke?.();
      active.current = null;
      if (!signal.aborted) setBusy(false);
      controller.abort();
    }
  }

  if (available === null) return null;
  return <Panel title="Owner exception history">
    {!available && !resume && <OwnerRedirectWarning/>}
    <form className="stack narrow" onSubmit={event => { event.preventDefault(); void load(); }}>
      <label>Exception grant ID<input value={grant} maxLength={36} autoComplete="off" spellCheck={false}
        disabled={busy} onChange={event => { setGrant(event.target.value); setPage(undefined); setError(undefined); }}/></label>
      <button type="submit" disabled={busy || !uuid(grant.trim())}>Verify owner and view history</button>
    </form>
    <Feedback error={error} pending={busy}/>
    {page && <>
      {page.rows.length ? <Table caption="Retained exception decisions" data={page.rows} columns={[
        { key: 'request', title: 'Request ID' }, { key: 'action' }, { key: 'outcome' },
        { key: 'at', title: 'Recorded at (UTC)' }, { key: 'expiresAt', title: 'Expiry (UTC)' },
      ]}/> : <p>No remaining decisions for this grant.</p>}
      <button type="button" onClick={() => downloadGovernancePage('exception-history.json', page)}>Download history JSON</button>
      {page.nextAfter && <button type="button" onClick={() => void load(page.nextAfter ?? undefined)}>Verify owner and view later decisions</button>}
    </>}
  </Panel>;
}
