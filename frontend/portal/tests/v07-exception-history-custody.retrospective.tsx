import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { ownerRegistrationAvailable, signIn, type SignInResult } from '../src/auth';
import { ExceptionHistory } from '../src/pages/exception-history';
import { downloadGovernancePage } from '../src/pages/governance-download';
import { createScope, DataScope } from '../src/session';

vi.mock('../src/auth', () => ({ ownerRegistrationAvailable: vi.fn(), signIn: vi.fn() }));
vi.mock('../src/pages/governance-download', () => ({ downloadGovernancePage: vi.fn() }));

const id = (index: number) => `12000000-0000-0000-0000-${String(index).padStart(12, '0')}`;
const workspace = id(1);
const other = id(2);
const grant = id(3);
const at = '2026-12-10T12:00:02+00:00';
const expiry = '2026-12-10T12:00:03+00:00';
const cursor = '639009648020000000.0.12000000000000000000000000000003.5';

const route = (scope: string) => `/api/v1/workspaces/${scope}/governance/exception-history/${grant}`;
const decision = (request: string, outcome: string) => ({ request, action: 'Use', outcome, at, expiresAt: expiry });
const page = (scope: string, rows: ReturnType<typeof decision>[], nextAfter: string | null = null) =>
  ({ workspace: scope, grant, source: 'retained-exception-decisions', rows, nextAfter });

beforeEach(() => { vi.mocked(ownerRegistrationAvailable).mockResolvedValue(true); });
afterEach(() => { cleanup(); vi.resetAllMocks(); vi.restoreAllMocks(); });

function makeScope(scope: string) {
  return createScope('ordinary-fixture', scope, () => {}, new AbortController().signal);
}

function view(boundary: ReturnType<typeof makeScope>) {
  const { scope } = boundary;
  return <DataScope scope={scope} key={scope.generation}><ExceptionHistory workspace={scope.workspace}/></DataScope>;
}

function proof(secret: string): SignInResult & { revoke: ReturnType<typeof vi.fn<() => Promise<void>>> } {
  return { secret, expires: null, canReadIdentity: false, revoke: vi.fn().mockResolvedValue(undefined) };
}

function deferred<T>() {
  let release!: (value: T) => void;
  const promise = new Promise<T>(resolve => { release = resolve; });
  return { promise, release };
}

async function start() {
  fireEvent.change(await screen.findByRole('textbox', { name: 'Exception grant ID' }), { target: { value: grant } });
  fireEvent.click(screen.getByRole('button', { name: 'Verify owner and view history' }));
}

it('binds a fresh owner grant to the exact next page, exports the redacted order and revokes both proofs', async () => {
  const first = proof('fixture-first-owner-proof');
  const second = proof('fixture-second-owner-proof');
  vi.mocked(signIn).mockResolvedValueOnce(first).mockResolvedValueOnce(second);
  const firstPage = page(workspace, Array.from({ length: 25 }, (_, index) => decision(id(index + 10), 'Exceptional')), cursor);
  const secondPage = page(workspace, [decision(id(35), 'Expired'), decision(id(36), 'Reconciled')]);
  const requests: { target: string; authorization: string | null }[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input));
    requests.push({ target: url.pathname + url.search, authorization: new Headers(init?.headers).get('Authorization') });
    const payload = url.searchParams.get('after') === cursor ? secondPage : firstPage;
    return Response.json({ ...payload, rows: payload.rows.map(row => ({ ...row, binding: 'private-sentinel' })) });
  });
  render(view(makeScope(workspace)));

  await start();
  expect(within(await screen.findByRole('table')).getAllByRole('row')).toHaveLength(26);
  expect(first.revoke).toHaveBeenCalledTimes(1);
  fireEvent.click(screen.getByRole('button', { name: 'Verify owner and view later decisions' }));
  const table = within(await screen.findByRole('table'));
  expect(table.getAllByRole('row').slice(1).map(row => within(row).getAllByRole('cell')[2]?.textContent))
    .toEqual(['Expired', 'Reconciled']);
  expect(screen.queryByRole('button', { name: 'Verify owner and view later decisions' })).toBeNull();
  expect(second.revoke).toHaveBeenCalledTimes(1);
  expect(vi.mocked(signIn).mock.calls.map(([, purpose, native]) => [purpose, native])).toEqual([
    ['exception', true], ['exception', true],
  ]);
  expect(requests).toEqual([
    { target: route(workspace), authorization: 'Bearer fixture-first-owner-proof' },
    { target: route(workspace) + '?after=' + cursor, authorization: 'Bearer fixture-second-owner-proof' },
  ]);
  fireEvent.click(screen.getByRole('button', { name: 'Download history JSON' }));
  expect(downloadGovernancePage).toHaveBeenCalledExactlyOnceWith('exception-history.json', secondPage);
});

it('revokes a proof returned after the selected workspace closes without making a history request', async () => {
  const first = makeScope(workspace);
  const pending = deferred<SignInResult>();
  const late = proof('fixture-late-owner-proof');
  vi.mocked(signIn).mockReturnValueOnce(pending.promise);
  const sent = vi.spyOn(globalThis, 'fetch');
  const rendered = render(view(first));

  await start();
  const [signal] = vi.mocked(signIn).mock.calls[0]!;
  rendered.unmount();
  expect(signal.aborted).toBe(true);
  await act(async () => { pending.release(late); });
  expect(sent).not.toHaveBeenCalled();
  expect(late.revoke).toHaveBeenCalledTimes(1);
  expect(downloadGovernancePage).not.toHaveBeenCalled();
});

it('drops a late history response on workspace change without replacing the new scoped page', async () => {
  const old = makeScope(workspace);
  const next = makeScope(other);
  const first = proof('fixture-old-owner-proof');
  const second = proof('fixture-new-owner-proof');
  vi.mocked(signIn).mockResolvedValueOnce(first).mockResolvedValueOnce(second);
  const prior = deferred<Response>();
  const oldPage = page(workspace, [decision(id(40), 'Unconfirmed')]);
  const nextPage = page(other, [decision(id(50), 'Resolved')]);
  const calls: { path: string; authorization: string | null; signal?: AbortSignal | null }[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input)).pathname;
    calls.push({ path, authorization: new Headers(init?.headers).get('Authorization'), signal: init?.signal });
    return path === route(workspace) ? prior.promise : Response.json(nextPage);
  });
  const rendered = render(view(old));
  await start();
  await waitFor(() => expect(calls).toHaveLength(1));
  old.dispose();
  rendered.rerender(view(next));
  expect(calls[0]?.signal?.aborted).toBe(true);
  await start();
  expect(within(await screen.findByRole('table')).getByRole('cell', { name: 'Resolved' })).toBeTruthy();
  await act(async () => { prior.release(Response.json(oldPage)); });

  expect(screen.queryByRole('cell', { name: 'Unconfirmed' })).toBeNull();
  expect(screen.getByRole('cell', { name: 'Resolved' })).toBeTruthy();
  expect(first.revoke).toHaveBeenCalledTimes(1);
  expect(second.revoke).toHaveBeenCalledTimes(1);
  expect(calls.map(({ path, authorization }) => ({ path, authorization }))).toEqual([
    { path: route(workspace), authorization: 'Bearer fixture-old-owner-proof' },
    { path: route(other), authorization: 'Bearer fixture-new-owner-proof' },
  ]);
  fireEvent.click(screen.getByRole('button', { name: 'Download history JSON' }));
  expect(downloadGovernancePage).toHaveBeenCalledExactlyOnceWith('exception-history.json', nextPage);
});
