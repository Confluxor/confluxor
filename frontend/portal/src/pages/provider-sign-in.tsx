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
const results = {
  completed: 'The last sign-in completed.',
  cancelled: 'The last sign-in was cancelled.',
  'timed-out': 'The last sign-in timed out.',
  declined: 'The last sign-in was declined.',
  'different-account': 'The last sign-in used a different account, which needs administrator approval.',
  failed: 'The last sign-in failed.',
} as const;
type Effect = 'start' | 'confirm' | 'cancel' | 'sign-out';
type Command = { operation: string; expectedRevision?: string };
const invalid = () => new ApiError(0, 'Provider sign-in status could not be verified.');
const known = <T extends object>(names: T, value: unknown): value is keyof T => typeof value === 'string' && Object.hasOwn(names, value);

export function signInStatus(raw: unknown) {
  const { version, revision, state, confirmByUtc, attempt, lastAttempt, remoteSignOut } = record(raw);
  if (version !== 1 || !digest(revision) || revision !== revision.toLowerCase() || !known(states, state) ||
      !(confirmByUtc === null || utcTimestamp(confirmByUtc) && state !== 'signed-out') ||
      !(remoteSignOut === null || (remoteSignOut === 'confirmed' || remoteSignOut === 'unconfirmed') &&
        (state === 'signed-out' || state === 'signing-out'))) throw invalid();
  const open = attempt === null ? null : record(attempt);
  const last = lastAttempt === null ? null : record(lastAttempt);
  if (open && (!uuid(open.operation) || !utcTimestamp(open.expiresAtUtc) || state === 'signing-out') ||
      last && (!uuid(last.operation) || !known(results, last.result))) throw invalid();
  return { revision, state, confirmByUtc, remoteSignOut,
    attempt: open && { operation: open.operation as string, expiresAtUtc: open.expiresAtUtc as string },
    lastResult: last && last.result as keyof typeof results };
}
type Status = ReturnType<typeof signInStatus>;

function SignInActions({ status, refetch }: { status?: Status; refetch: () => Promise<unknown> }) {
  const effect = useAction<{ effect: Effect; revision: string }>();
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
        return { effect: next, revision: answer.revision };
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
      {status.attempt ? <button type="button" disabled={effect.busy} onClick={() => submit('cancel', status)}>Cancel sign-in</button> :
        status.state !== 'signing-out' && <button type="button" className={confirmFirst ? undefined : 'primary'} disabled={effect.busy}
          onClick={() => submit('start', status)}>{status.state === 'signed-out' ? 'Sign in to ChatGPT' : 'Sign in again'}</button>}
      {(confirmFirst || status.state === 'signed-in') && <button type="button" className={confirmFirst ? 'primary' : undefined}
        disabled={effect.busy} onClick={() => submit('confirm', status)}>Confirm account limits</button>}
      {/* A new revision closes the question, so it never applies to a newer sign-in. */}
      {status.state !== 'signed-out' && status.state !== 'signing-out' && <Confirm key={status.revision} label="Sign out"
        disabled={effect.busy} action={() => submit('sign-out', status)}>
        <p>The sender stops, active ChatGPT calls end, and new calls are refused until you sign in again.</p>
      </Confirm>}
    </div>}
    <Feedback pending={effect.busy} error={effect.error}/>
    {effect.result?.effect === 'confirm' && effect.result.revision === status?.revision &&
      <p role="status">Confirm the account limits on the computer that runs Confluxor.</p>}
  </>;
}

export function ProviderSignIn({ manage }: { manage: boolean }) {
  const view = useRead(route, signInStatus, { poll: 30_000 });
  if (accessDenied(view.error)) return null;
  const status = view.error ? undefined : view.data;
  return <Panel title="ChatGPT sign-in" actions={<Refresh query={view}>Refresh sign-in status</Refresh>}>
    <Feedback pending={view.isPending}/>
    {view.error && <p className="notice error" role="alert">The sign-in status is unavailable. This does not mean that ChatGPT is signed out.</p>}
    {status && <>
      <p><Badge value={states[status.state][0]}/> {states[status.state][1]}</p>
      {status.remoteSignOut === 'unconfirmed' && <p className="notice">OpenAI did not confirm that its session ended. Disconnect the app in ChatGPT Settings.</p>}
      {status.confirmByUtc && <Facts data={{ confirmAccountLimitsBy: status.confirmByUtc }}/>}
      {status.attempt ? <><p role="status">A sign-in is open. Finish it on the computer that runs Confluxor.</p>
        <Facts data={{ signInEndsAt: status.attempt.expiresAtUtc }}/></> :
        status.lastResult && <p>{results[status.lastResult]}</p>}
    </>}
    {manage && <SignInActions status={status} refetch={view.refetch}/>}
  </Panel>;
}
