import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { ownerRegistrationAvailable, signIn } from '../src/auth';
import { ExceptionHistory, exceptionHistory } from '../src/pages/exception-history';
import { downloadGovernancePage } from '../src/pages/governance-download';
import { DataScope, createScope } from '../src/session';

vi.mock('../src/auth', () => ({ ownerRegistrationAvailable: vi.fn(), signIn: vi.fn() }));
vi.mock('../src/pages/governance-download', () => ({ downloadGovernancePage: vi.fn() }));
const id = (i: number) => '10000000-0000-0000-0000-' + String(i).padStart(12, '0');
const [workspace, grant, request] = [1, 2, 3].map(id) as [string, string, string];
const at = '2026-12-10T12:00:02+00:00';
const expiresAt = '2026-12-10T12:00:01+00:00';
const row = { request, action: 'Restore', outcome: 'Expired', at, expiresAt };
const envelope = { workspace, grant, rows: [row], source: 'retained-exception-decisions', nextAfter: null };
const protectedValue = 'private-payload';
const cursor = '639009648020000000.0.10000000000000000000000000000003.5';

afterEach(() => { cleanup(); vi.resetAllMocks(); vi.restoreAllMocks(); });

it('rejects other tenants, grants and invalid cursors, and keeps only the decision fields', () => {
  for (const data of [{workspace: id(7)}, {grant: id(7)}, {nextAfter: cursor}, {source: 'archive'},
    {rows: [{...row, outcome: 'Unknown'}]}])
    expect(() => exceptionHistory({...envelope, ...data}, workspace, grant)).toThrow();
  expect(exceptionHistory({...envelope, rows: [{...row, binding: protectedValue}], secret: protectedValue}, workspace, grant))
    .toEqual(envelope);
});

it('uses fresh owner authorization for each page, exports ordered redacted JSON, and clears a denied page', async () => {
  vi.mocked(ownerRegistrationAvailable).mockResolvedValue(false);
  vi.mocked(signIn).mockResolvedValue({secret: 'synthetic-owner-proof', expires: null, canReadIdentity: false});
  const initial = {...envelope, nextAfter: cursor, rows: Array.from({length: 25}, (_, i) => ({...row, request: id(i + 10)}))};
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input));
    const headers = new Headers(init?.headers);
    expect(headers.get('Authorization')).toBe('Bearer synthetic-owner-proof');
    expect(url.pathname).toBe('/api/v1/workspaces/' + workspace + '/governance/exception-history/' + grant);
    return url.searchParams.get('after') === cursor ? new Response(null, {status: 404}) :
      new Response(JSON.stringify({...initial, binding: protectedValue}), {status: 200});
  });
  const { scope } = createScope('ordinary-proof', workspace, () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><ExceptionHistory workspace={workspace}/></DataScope>);
  fireEvent.change(await screen.findByRole('textbox', {name: 'Exception grant ID'}), {target: {value: grant}});
  fireEvent.click(screen.getByRole('button', {name: 'Verify owner and view history'}));
  await screen.findByRole('table');
  fireEvent.click(screen.getByRole('button', {name: 'Download history JSON'}));
  expect(downloadGovernancePage).toHaveBeenCalledWith('exception-history.json', initial);
  fireEvent.click(screen.getByRole('button', {name: 'Verify owner and view later decisions'}));
  await waitFor(() => expect(fetch).toHaveBeenCalledTimes(2));
  await screen.findByRole('alert');
  expect(screen.queryByRole('table')).toBeNull();
  expect(signIn).toHaveBeenCalledTimes(2);
  expect(signIn).toHaveBeenLastCalledWith(expect.any(AbortSignal), 'exception', false, undefined,
    {purpose: 'exception', workspace, grant, after: cursor});
});
