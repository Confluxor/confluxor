import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { directoryPage, WorkspaceDirectory } from '../src/pages/workspace-directory';
import { pendingResponse } from './pending-response';

const first = '10000000-0000-0000-0000-000000000001';
const second = '20000000-0000-0000-0000-000000000002';
const entry = { id:first, relation:'active', membershipRevision:1 };
const page = { entries:[entry], nextAfter:null, asOfUtc:'2026-12-09T01:00:00.1234567+00:00' };
const json = (value: unknown, status = 200) => new Response(JSON.stringify(value), {status});
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it.each([
  null, {...page, entries:{}}, {...page, entries:Array.from({length:51}, () => entry)}, {...page, entries:[entry,entry]},
  {...page, asOfUtc:123}, {...page, asOfUtc:'tomorrow'}, {...page, nextAfter:second}, {...page, nextAfter:'arbitrary'},
  {...page, entries:[{...entry, id:null}]}, {...page, entries:[{...entry, membershipRevision:-1}]},
  {...page, entries:[{...entry, relation:'disabled'}]}, {...page, entries:[{...entry, displayName:' '}]},
  {...page, entries:[{...entry, displayName:32}]}, {...page, entries:[{...entry, displayName:'a'.repeat(257)}]},
])('rejects malformed or ambiguous directory metadata %#', value => {
  expect(() => directoryPage(value)).toThrow();
});

it('shows only returned workspaces and traverses current, prior and empty pages without granting access', async () => {
  const open = vi.fn();
  const urls: URL[] = [];
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input));
    urls.push(url);
    expect(init?.cache).toBe('no-store');
    return json(url.searchParams.has('after') ? {...page, entries:[]} : {...page, entries:[{...entry, displayName:'Private workspace'},{...entry, id:second, relation:'invited'}], nextAfter:second});
  });
  const {scope} = createScope('synthetic','',vi.fn(),new AbortController().signal);
  render(<DataScope scope={scope}><WorkspaceDirectory open={open}/></DataScope>);
  fireEvent.click(await screen.findByRole('button',{name:'Private workspace'}));
  expect(open).toHaveBeenCalledExactlyOnceWith(first);
  expect(screen.getByRole('button',{name:second})).toBeTruthy();
  fireEvent.click(screen.getByRole('button',{name:'More workspaces'}));
  await screen.findByText('No workspaces on this page.');
  expect((screen.getByRole('button',{name:'More workspaces'}) as HTMLButtonElement).disabled).toBe(true);
  fireEvent.click(screen.getByRole('button',{name:'Previous workspaces'}));
  await screen.findByRole('button',{name:'Private workspace'});
  await waitFor(() => expect(urls.at(-1)?.searchParams.has('after')).toBe(false));
  fetch.mockResolvedValue(json({},403));
  fireEvent.click(screen.getByRole('button',{name:'Refresh directory'}));
  await screen.findByRole('alert');
  expect(screen.queryByRole('button',{name:'Private workspace'})).toBeNull();
  expect(new Set(urls.map(url => url.pathname))).toEqual(new Set(['/api/v1/session/workspaces']));
  expect(urls[1]?.search).toBe('?limit=50&after='+second);
});

it('discards a pending directory when its session ends', async () => {
  const old = pendingResponse();
  const fetch = vi.spyOn(globalThis,'fetch').mockReturnValue(old.promise);
  const lifetime = new AbortController();
  const {scope} = createScope('synthetic','',vi.fn(),lifetime.signal);
  const view = render(<DataScope scope={scope}><WorkspaceDirectory open={vi.fn()}/></DataScope>);
  await waitFor(() => expect(fetch).toHaveBeenCalledTimes(1));
  lifetime.abort();
  view.unmount();
  expect(fetch.mock.calls[0]?.[1]?.signal?.aborted).toBe(true);
  await act(async () => { old.resolve(json(page)); await old.promise; });
  expect(screen.queryByRole('button',{name:first})).toBeNull();
});
