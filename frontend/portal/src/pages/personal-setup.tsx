import { useEffect, useRef, useState } from 'react';
import { ApiError, record, sameId, scopedRequest, uuid } from '../api';
import { ownerRegistrationAvailable, signIn } from '../auth';
import { Feedback, Panel } from '../ui';
import { t } from '../i18n';

type Status = { state: 'unclaimed' | 'existing' } | { state: 'claimed'; workspace: string; receipt: string };
const invalid = () => new ApiError(0, t('Personal setup could not be verified.'));

export function setupStatus(value: unknown, principal: string): Status {
  const data = record(value);
  if (!sameId(data.owner, principal)) throw new ApiError(403, t('Sign in with the same account in both windows.'));
  if (data.state === 'claimed' && data.revision === 1 && uuid(data.personalWorkspace) && uuid(data.readinessReceipt))
    return { state: 'claimed', workspace: data.personalWorkspace, receipt: data.readinessReceipt };
  if ((data.state === 'unclaimed' && data.revision === 0 || data.state === 'existing' && data.revision === 1) &&
    data.personalWorkspace === undefined && data.readinessReceipt === undefined) return { state: data.state };
  throw invalid();
}
export function setupResult(value: unknown, principal: string): Status {
  const data = record(value);
  if (data.state !== 'claimed' || data.revision !== 1 || !sameId(data.owner, principal) || !uuid(data.workspace) || !uuid(data.receipt)) throw invalid();
  return { state:'claimed', workspace:data.workspace, receipt:data.receipt };
}
export function setupName(raw: string): string | null {
  const name = raw.normalize('NFC').trim();
  return name.length > 0 && name.length <= 128 && !/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(raw) ? name : null;
}

type Intent = { operation: string; displayName: string; expectedRevision: 0; expectedOwner: string };
export function PersonalSetup({ principal, lifetime, open, local = false, accountBacked = false }: {
  principal: string; lifetime: AbortSignal; open: (workspace: string) => void; local?: boolean; accountBacked?: boolean;
}) {
  const [available,setAvailable] = useState<boolean | null>(local ? true : null);
  const [status,setStatus] = useState<Status | null>(null);
  const [name,setName] = useState(local ? t('Personal workspace') : '');
  const [error,setError] = useState<Error>();
  const [busy,setBusy] = useState(false);
  const [intent,setIntent] = useState<Intent | null>(null);
  const pending = useRef<AbortController | null>(null);
  useEffect(() => {
    if (local) return () => pending.current?.abort();
    const life = new AbortController();
    const signal = AbortSignal.any([life.signal, lifetime]);
    void ownerRegistrationAvailable(signal).then(native => { if (!signal.aborted) setAvailable(native); }).catch(() => undefined);
    return () => { life.abort(); pending.current?.abort(); };
  }, [lifetime, local]);

  async function check(create: boolean) {
    if (pending.current || lifetime.aborted) return;
    const requestLife = new AbortController();
    pending.current = requestLife;
    const signal = AbortSignal.any([lifetime, requestLife.signal]);
    setBusy(true);
    setError(undefined);
    let revoke: (() => Promise<void>) | undefined;
    try {
      // Each user gesture gets a separate, short-lived owner token. Never reuse it for workspace APIs.
      const proof = await signIn(signal, 'bootstrap', available === true);
      revoke = proof.revoke;
      const request = scopedRequest(proof.secret, signal, () => undefined);
      const current = await request('/api/v1/bootstrap/status', value => setupStatus(value, principal));
      if (!create || current.state !== 'unclaimed') {
        setStatus(current);
        if (current.state !== 'unclaimed') setIntent(null);
        return;
      }
      const normalized = setupName(name);
      if (!normalized) throw invalid();
      const submission = intent ?? { operation:crypto.randomUUID(), expectedRevision:0, expectedOwner:principal, displayName:normalized } satisfies Intent;
      setIntent(submission);
      const result = await request('/api/v1/bootstrap/personal-workspace', value => setupResult(value,principal), { method:'POST', body:submission });
      setStatus(result);
      setIntent(null);
      if (local && result.state === 'claimed') open(result.workspace);
    } catch (reason) {
      if (!signal.aborted) {
        setStatus(null);
        setError(reason instanceof Error ? reason : invalid());
      }
    } finally {
      void revoke?.();
      pending.current = null;
      if (!signal.aborted) setBusy(false);
      requestLife.abort();
    }
  }

  if (available === null) return null;
  if (local) return <Panel title={t('Create your workspace')}>
    <Feedback error={error} pending={busy}/>
    {status?.state === 'existing' ? <p>{t('This installation already has workspaces. Contact the installation administrator to get access.')}</p> :
      status?.state === 'claimed' ? <button type="button" onClick={() => open(status.workspace)}>{t('Open personal workspace')}</button> :
      <form className="stack narrow" onSubmit={event => { event.preventDefault(); if (setupName(name)) void check(true); }}>
        <label>{t('Workspace name')}<input dir="auto" required aria-describedby="personal-workspace-name" maxLength={128} value={name} disabled={busy || !!intent} onChange={event => setName(event.target.value)}/></label>
        <p id="personal-workspace-name">{accountBacked ? t('Choose a name for this workspace.') :
          t('Keep the suggested name or choose a label. macOS will ask you to confirm that you own this installation.')}</p>
        <button className="primary" type="submit" disabled={busy || !setupName(name)}>{intent ? t('Verify and retry creation') : t('Create personal workspace')}</button>
      </form>}
  </Panel>;
  return <Panel title={t('Personal installation setup')}>
    <Feedback error={error} pending={busy}/>
    {status?.state === 'existing' && <p>{t('This installation already has workspaces. Select one from your workspace directory.')}</p>}
    {status?.state === 'claimed' && <><p>{t('Personal workspace ready. Receipt')} <code>{status.receipt}</code></p>
      <button type="button" onClick={() => open(status.workspace)}>{t('Open personal workspace')}</button></>}
    {status?.state === 'unclaimed' ? <form className="stack narrow" onSubmit={event => { event.preventDefault(); if (setupName(name)) void check(true); }}>
      <label>{t('Personal workspace name')}<input dir="auto" required maxLength={128} value={name} disabled={busy || !!intent} onChange={event => setName(event.target.value)}/></label>
      <button type="submit" disabled={busy || !setupName(name)}>{t('Verify owner and create workspace')}</button>
    </form> : <button type="button" disabled={busy} onClick={() => void check(false)}>{t('Verify owner and check setup')}</button>}
  </Panel>;
}
