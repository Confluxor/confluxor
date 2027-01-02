import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { InstallationAdministration, installationGrants, useInstallation } from '../src/pages/installation';
import { ApiError } from '../src/api';
import { signInStatus } from '../src/pages/provider-sign-in';

const actor = '00000000-0000-0000-0000-000000000001';
const attempt = '00000000-0000-0000-0000-000000000002';
const read = 'installation.providers.sign-in.read';
const manage = 'installation.providers.sign-in.manage';
const route = '/api/v1/platform/providers/sign-in';
const later = '2026-12-28T18:00:00Z';
const signedIn = { version: 1, revision: 'a'.repeat(64), state: 'signed-in', confirmByUtc: later, attempt: null, lastAttempt: null,
  remoteSignOut: null, activationPending: false };
const signedOut = { ...signedIn, state: 'signed-out', confirmByUtc: null };
const opened = { ...signedOut, revision: 'b'.repeat(64), attempt: { kind: 'sign-in', operation: attempt, expiresAtUtc: later } };
const cap = (grants: string[], changed?: string) => ({ principal: actor, identityKind: 'user', authorizationVersion: 1, workspace: null,
  installationGrants: grants.map(operation => ({ operation, scope: 'installation', revision: (changed === operation ? 'b' : 'a').repeat(64) })) });
const json = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });

beforeEach(() => {
  HTMLDialogElement.prototype.showModal = function () { this.setAttribute('open', ''); };
  HTMLDialogElement.prototype.close = function () { this.removeAttribute('open'); };
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function admin(guard: { status: unknown; code?: number; reply?: (path: string, body: Record<string, unknown>) => Response }, grants = [read, manage]) {
  const sent: { path: string; body: Record<string, unknown> }[] = [];
  let reads = 0;
  const session = { principal: actor, canReadIdentity: true, secret: 'synthetic-session', life: new AbortController() };
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const { pathname } = new URL(String(input));
    if (pathname.endsWith('/capabilities')) return json(cap(grants));
    if (pathname === route) { reads++; return json(guard.status, guard.code); }
    const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
    sent.push({ path: pathname.slice(route.length + 1), body });
    return guard.reply!(pathname, body);
  });
  function App() {
    const access = useInstallation(session);
    return access ? <InstallationAdministration access={access}/> : null;
  }
  render(<App/>);
  return { sent, reads: () => reads };
}
const button = (name: string) => screen.findByRole('button', { name });

it('needs the read grant, at the same activation, before it offers management', () => {
  expect(installationGrants(cap([manage]), actor).has(manage)).toBe(false);
  expect(installationGrants(cap([read, manage], manage), actor).has(manage)).toBe(false);
  expect(installationGrants(cap([read, manage]), actor).has(manage)).toBe(true);
});

it.each([
  ['signed-out', 'Signed out', 'Sign in to ChatGPT', false, false],
  ['signed-in', 'Signed in', 'Sign in again', true, true],
  ['confirmation-needed', 'Confirmation needed', 'Sign in again', true, true],
  ['sign-in-needed', 'Sign-in needed', 'Sign in again', false, true],
  ['signing-out', 'Signing out', null, false, false],
])('shows %s and only the actions that fit it', async (state, name, signIn, confirm, signOut) => {
  admin({ status: { ...signedOut, state } });
  await screen.findByText(name, { selector: '.badge' });
  for (const label of ['Sign in to ChatGPT', 'Sign in again'])
    expect(screen.queryByRole('button', { name: label }) !== null).toBe(label === signIn);
  expect(screen.queryByRole('button', { name: 'Confirm account limits' }) !== null).toBe(confirm);
  expect(screen.queryByRole('button', { name: 'Sign out' }) !== null).toBe(signOut);
  expect(screen.queryByRole('button', { name: 'Cancel sign-in' })).toBeNull();
});

it('does not offer the subscription before the sender is activated', async () => {
  admin({ status: { ...signedIn, activationPending: true } });
  await screen.findByText('Waiting for activation', { selector: '.badge' });
  expect(screen.queryByText('This installation can use the ChatGPT subscription.')).toBeNull();
  expect(screen.getByRole('button', { name: 'Sign out' })).toBeTruthy();
});

it('shows the status without any action to a reader', async () => {
  admin({ status: opened }, [read]);
  await screen.findByText(/A sign-in is open/);
  expect(screen.getAllByRole('button').map(item => item.textContent)).toEqual(['Refresh sign-in status']);
});

it('starts a sign-in with a new operation and the revision on screen, then cancels that sign-in', async () => {
  const guard = { status: signedOut as unknown, reply: () => { guard.status = opened; return json(opened); } };
  const { sent } = admin(guard);
  fireEvent.click(await button('Sign in to ChatGPT'));
  const cancel = await button('Cancel sign-in');
  expect(sent).toEqual([{ path: 'start', body: { version: 1, operation: expect.stringMatching(/^[a-f0-9-]{36}$/), expectedRevision: signedOut.revision } }]);
  expect(screen.queryByRole('button', { name: 'Sign in to ChatGPT' })).toBeNull();
  const cancelled = { ...signedOut, revision: 'c'.repeat(64), lastAttempt: { kind: 'sign-in', operation: attempt, result: 'cancelled' } };
  guard.reply = () => { guard.status = cancelled; return json(cancelled); };
  fireEvent.click(cancel);
  await screen.findByText('The last sign-in was cancelled.');
  expect(sent[1]).toEqual({ path: 'cancel', body: { version: 1, operation: attempt } });
});

it('shows an open confirmation as such, without another request, and then its result', async () => {
  const due = { ...signedIn, state: 'confirmation-needed', confirmByUtc: null };
  const asked = { ...due, revision: 'f'.repeat(64), attempt: { kind: 'confirm', operation: attempt, expiresAtUtc: later } };
  const guard = { status: due as unknown, reply: () => { guard.status = asked; return json(asked); } };
  const { sent } = admin(guard);
  fireEvent.click(await button('Confirm account limits'));
  await screen.findByText(/A confirmation is open/);
  expect(document.body.textContent).not.toMatch(/sign-in is open/);
  expect(sent).toEqual([{ path: 'confirm', body: { version: 1, operation: expect.any(String), expectedRevision: due.revision } }]);
  expect(screen.getAllByRole('button').map(item => item.textContent)).toEqual(['Refresh sign-in status', 'Sign out']);
  guard.status = { ...due, revision: 'e'.repeat(64), lastAttempt: { kind: 'confirm', operation: attempt, result: 'declined' } };
  fireEvent.click(await button('Refresh sign-in status'));
  await screen.findByText('The last confirmation was declined.');
  await button('Confirm account limits');
});

it.each(['signed-in', 'confirmation-needed'])('offers no confirmation while a sign-in is open in %s', async state => {
  admin({ status: { ...signedIn, state, attempt: opened.attempt } });
  await button('Cancel sign-in');
  expect(screen.queryByRole('button', { name: 'Confirm account limits' })).toBeNull();
});

it('says when the session at OpenAI may remain after sign-out', async () => {
  const guard = { status: { ...signedOut, state: 'signing-out', remoteSignOut: 'unconfirmed' } as unknown };
  admin(guard);
  await screen.findByText(/Disconnect the app in ChatGPT Settings/);
  guard.status = { ...signedOut, remoteSignOut: 'unconfirmed' };
  fireEvent.click(await button('Refresh sign-in status'));
  await screen.findByText('Signed out', { selector: '.badge' });
  expect(screen.queryByText(/Disconnect the app in ChatGPT Settings/)).not.toBeNull();
  guard.status = { ...signedOut, remoteSignOut: 'confirmed' };
  fireEvent.click(await button('Refresh sign-in status'));
  await waitFor(() => expect(screen.queryByText(/Disconnect the app/)).toBeNull());
});

it('asks before it signs out and sends nothing when the owner backs out', async () => {
  const leaving = { ...signedOut, state: 'signing-out' };
  const guard = { status: signedIn as unknown, reply: () => { guard.status = leaving; return json(leaving); } };
  const { sent } = admin(guard);
  fireEvent.click(await button('Sign out'));
  const dialog = await screen.findByRole('dialog');
  expect(dialog.textContent).toContain('active ChatGPT calls end');
  fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(sent).toEqual([]);
  fireEvent.click(await button('Sign out'));
  fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  await screen.findByText('Signing out', { selector: '.badge' });
  expect(sent).toEqual([{ path: 'sign-out', body: { version: 1, operation: expect.any(String), expectedRevision: signedIn.revision } }]);
});

it('repeats a request whose answer was lost with the same operation', async () => {
  const { sent } = admin({ status: signedOut, reply: () => json({}, 503) });
  fireEvent.click(await button('Sign in to ChatGPT'));
  await screen.findByRole('alert');
  fireEvent.click(await button('Sign in to ChatGPT'));
  await waitFor(() => expect(sent).toHaveLength(2));
  expect(sent[1]).toEqual(sent[0]);
});

it('keeps an unanswered request while the status is unavailable too', async () => {
  const guard = { status: signedOut as unknown, code: 200, reply: () => { guard.code = 503; return json({}, 503); } };
  const { sent } = admin(guard);
  fireEvent.click(await button('Sign in to ChatGPT'));
  await screen.findByText(/does not mean that ChatGPT is signed out/);
  expect(screen.getAllByRole('alert')).toHaveLength(2);
  expect(screen.queryByRole('button', { name: 'Sign in to ChatGPT' })).toBeNull();
  guard.code = 200;
  fireEvent.click(await button('Refresh sign-in status'));
  fireEvent.click(await button('Sign in to ChatGPT'));
  await waitFor(() => expect(sent).toHaveLength(2));
  expect(sent[1]).toEqual(sent[0]);
});

it('uses a new operation after a refusal, even when the revision did not change', async () => {
  const { sent } = admin({ status: signedOut, reply: () => json({}, 409) });
  fireEvent.click(await button('Sign in to ChatGPT'));
  await screen.findByRole('alert');
  fireEvent.click(await button('Sign in to ChatGPT'));
  await waitFor(() => expect(sent).toHaveLength(2));
  expect(sent[1]!.body.operation).not.toBe(sent[0]!.body.operation);
});

it('closes the sign-out question when the sign-in changes', async () => {
  const guard = { status: signedIn as unknown };
  const { sent, reads } = admin(guard);
  fireEvent.click(await button('Sign out'));
  await screen.findByRole('dialog');
  guard.status = { ...signedIn, revision: 'e'.repeat(64) };
  fireEvent.click(await button('Refresh sign-in status'));
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  expect(reads()).toBe(2);
  expect(sent).toEqual([]);
});

it('reads the status again after a conflict and uses the new revision with a new operation', async () => {
  const guard = { status: signedOut as unknown, reply: () => {
    guard.status = { ...signedOut, revision: 'd'.repeat(64), lastAttempt: { kind: 'sign-in', operation: attempt, result: 'failed' } };
    return json({}, 409);
  } };
  const { sent, reads } = admin(guard);
  fireEvent.click(await button('Sign in to ChatGPT'));
  await screen.findByText('The last sign-in failed.');
  expect(reads()).toBe(2);
  fireEvent.click(await button('Sign in to ChatGPT'));
  await waitFor(() => expect(sent).toHaveLength(2));
  expect(sent[1]!.body.expectedRevision).toBe('d'.repeat(64));
  expect(sent[1]!.body.operation).not.toBe(sent[0]!.body.operation);
});

it.each([[503, signedIn], [200, { ...signedIn, state: 'unknown' }]])('never shows an unavailable guard as signed out (%s)', async (code, status) => {
  admin({ status, code });
  expect((await screen.findByRole('alert')).textContent).toContain('does not mean that ChatGPT is signed out');
  expect(screen.queryByText('Signed out')).toBeNull();
  expect(screen.queryByRole('button', { name: /^(Sign|Cancel)/ })).toBeNull();
});

it('does not show fields that the status should not carry', async () => {
  admin({ status: { ...signedIn, account: 'private-account', signInUrl: 'https://private.invalid/code' } });
  await screen.findByText('Signed in', { selector: '.badge' });
  expect(document.body.textContent).not.toMatch(/private/);
});

it.each([{ version: 2 }, { revision: 'A'.repeat(64) }, { revision: null }, { state: 'toString' }, { confirmByUtc: 'soon' },
  { state: 'signed-out' }, { state: 'expired' }, { remoteSignOut: 'confirmed' }, { remoteSignOut: 'unconfirmed' }, { remoteSignOut: undefined }, { activationPending: undefined },
  { state: 'signed-out', confirmByUtc: null, remoteSignOut: 'unknown' }, { attempt: undefined }, { attempt: { kind: 'sign-in', operation: 'x', expiresAtUtc: later } },
  { attempt: { kind: 'sign-in', operation: attempt, expiresAtUtc: null } }, { state: 'signing-out', attempt: opened.attempt },
  { lastAttempt: { kind: 'sign-in', operation: attempt, result: 'renewed' } }, { lastAttempt: { kind: 'sign-in', result: 'failed' } },
  { attempt: { operation: attempt, expiresAtUtc: later } }, { lastAttempt: { kind: 'sign-out', operation: attempt, result: 'failed' } },
  { attempt: opened.attempt, lastAttempt: { kind: 'sign-in', operation: attempt, result: 'completed' } }])('rejects an unverifiable status %#', change => {
  expect(() => signInStatus({ ...signedIn, ...change })).toThrow(ApiError);
});
