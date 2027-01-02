import { useRef } from 'react';
import { accessDenied, ApiError, digest, record, utcTimestamp, uuid } from '../api';
import { useAction, useRead } from '../session';
import { Badge, Confirm, Facts, Feedback, Panel, Refresh } from '../ui';

const route = '/api/v1/platform/providers/sign-in';
const states = {
  'signed-out': ['Signed out', 'No ChatGPT sign-in is stored for this installation.'],
  'signed-in': ['Signed in', 'This installation can use the ChatGPT subscription.'],
  'confirmation-needed': ['Confirmation needed', 'Calls are paused until the owner confirms the account limits.'],
  'sign-in-needed': ['Sign-in needed', 'The sign-in expired or was revoked. Sign in again to continue.'],
  'signing-out': ['Signing out', 'New calls are refused. Sign-out finishes when the sender has stopped and the credential is deleted.'],
} as const;
// Before activation the sign-in is stored but nothing can use it yet.
const waiting = {
  'signed-in': ['Waiting for activation', 'Signed in, but the ChatGPT sender is not set up yet, so no call can start.'],
  'signing-out': ['Signing out', 'Sign-out finishes when the stored sign-in is deleted.'],
} as const;
const kinds = { 'sign-in': 'sign-in', confirm: 'confirmation' } as const;
const results = {
  completed: 'completed',
  cancelled: 'was cancelled',
  'timed-out': 'timed out',
  declined: 'was declined',
  'different-account': 'used a different account, which needs administrator approval',
  failed: 'failed',
} as const;
type Effect = 'start' | 'confirm' | 'cancel' | 'sign-out';
type Command = { operation: string; expectedRevision?: string };
const invalid = () => new ApiError(0, 'Provider sign-in status could not be verified.');
const known = <T extends object>(names: T, value: unknown): value is keyof T => typeof value === 'string' && Object.hasOwn(names, value);

export function signInStatus(raw: unknown) {
  const { version, revision, state, confirmByUtc, attempt, lastAttempt, remoteSignOut, activationPending } = record(raw);
  if (version !== 1 || typeof activationPending !== 'boolean' || !digest(revision) || revision !== revision.toLowerCase() || !known(states, state) ||
      !(confirmByUtc === null || utcTimestamp(confirmByUtc) && state !== 'signed-out') ||
      !(remoteSignOut === null || (remoteSignOut === 'confirmed' || remoteSignOut === 'unconfirmed') &&
        (state === 'signed-out' || state === 'signing-out'))) throw invalid();
  const open = attempt === null ? null : record(attempt);
  const last = lastAttempt === null ? null : record(lastAttempt);
  if (open && (!known(kinds, open.kind) || !uuid(open.operation) || !utcTimestamp(open.expiresAtUtc) || state === 'signing-out') ||
      last && (!known(kinds, last.kind) || !uuid(last.operation) || !known(results, last.result) || last.operation === open?.operation)) throw invalid();
  return { revision, state, confirmByUtc, remoteSignOut, activationPending,
    attempt: open && { kind: open.kind as keyof typeof kinds, operation: open.operation as string, expiresAtUtc: open.expiresAtUtc as string },
    last: last && { kind: last.kind as keyof typeof kinds, result: last.result as keyof typeof results } };
}
type Status = ReturnType<typeof signInStatus>;

function SignInActions({ status, refetch }: { status?: Status; refetch: () => Promise<unknown> }) {
  const effect = useAction<Status>();
  const unanswered = useRef<{ effect: Effect; command: Command } | null>(null);

  function submit(next: Effect, { revision, attempt }: Status) {
    const last = unanswered.current;
    // A request whose answer was lost keeps its operation, so the guard applies it once.
    const command = next === 'cancel' ? { operation: attempt!.operation } :
      last?.effect === next && last.command.expectedRevision === revision ? last.command :
        { operation: crypto.randomUUID(), expectedRevision: revision };
    unanswered.current = { effect: next, command };
    void effect.run(async request => {
      try {
        const answer = await request(route + '/' + next, signInStatus, { method: 'POST', body: { version: 1, ...command } });
        unanswered.current = null;
        return answer;
      } catch (error) {
        // A refusal is an answer. Only an uncertain request is repeated.
        if (error instanceof ApiError && [400, 409].includes(error.status)) unanswered.current = null;
        void refetch();
        throw error;
      }
    });
  }
  const confirmFirst = status?.state === 'confirmation-needed';

  return <>
    {status && <div className="actions">
      {status.attempt?.kind === 'sign-in' &&
        <button type="button" disabled={effect.busy} onClick={() => submit('cancel', status)}>Cancel sign-in</button>}
      {!status.attempt && status.state !== 'signing-out' &&
        <button type="button" className={confirmFirst ? undefined : 'primary'} disabled={effect.busy}
          onClick={() => submit('start', status)}>{status.state === 'signed-out' ? 'Sign in to ChatGPT' : 'Sign in again'}</button>}
      {!status.attempt && (confirmFirst || status.state === 'signed-in') && <button type="button" className={confirmFirst ? 'primary' : undefined}
        disabled={effect.busy} onClick={() => submit('confirm', status)}>Confirm account limits</button>}
      {/* A new revision closes the question, so it never applies to a newer sign-in. */}
      {status.state !== 'signed-out' && status.state !== 'signing-out' && <Confirm key={status.revision} label="Sign out"
        disabled={effect.busy} action={() => submit('sign-out', status)}>
        <p>{status.activationPending ? 'The stored sign-in is deleted. You will have to sign in again.' :
          'The sender stops, active ChatGPT calls end, and new calls are refused until you sign in again.'}</p>
      </Confirm>}
    </div>}
    <Feedback pending={effect.busy} error={effect.error}/>
  </>;
}

export function ProviderSignIn({ manage }: { manage: boolean }) {
  const view = useRead(route, signInStatus, { poll: 30_000 });
  if (accessDenied(view.error)) return null;
  const status = view.error ? undefined : view.data;
  const shown = status && (status.activationPending && (status.state === 'signed-in' || status.state === 'signing-out') ?
    waiting[status.state] : states[status.state]);
  return <Panel title="ChatGPT sign-in" actions={<Refresh query={view}>Refresh sign-in status</Refresh>}>
    <Feedback pending={view.isPending}/>
    {view.error && <p className="notice error" role="alert">The sign-in status is unavailable. This does not mean that ChatGPT is signed out.</p>}
    {status && <>
      <p><Badge value={shown![0]}/> {shown![1]}</p>
      {status.remoteSignOut === 'unconfirmed' && <p className="notice">OpenAI did not confirm that its session ended. Disconnect the app in ChatGPT Settings.</p>}
      {status.confirmByUtc && <Facts data={{ confirmAccountLimitsBy: status.confirmByUtc }}/>}
      {status.attempt ? <><p role="status">A {kinds[status.attempt.kind]} is open. Finish it on the computer that runs Confluxor.</p>
        <Facts data={{ [status.attempt.kind === 'confirm' ? 'confirmationEndsAt' : 'signInEndsAt']: status.attempt.expiresAtUtc }}/></> :
        status.last && <p>The last {kinds[status.last.kind]} {results[status.last.result]}.</p>}
    </>}
    {manage && <SignInActions status={status} refetch={view.refetch}/>}
  </Panel>;
}
