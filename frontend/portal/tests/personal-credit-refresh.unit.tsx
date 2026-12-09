import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { Profiler } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import Engineer from '../src/pages/engineer';
import { createScope, DataScope } from '../src/session';
import { pendingResponse } from './pending-response';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

it.each(['successful', 'unavailable'] as const)('withholds cached credit in Usage before a %s refresh', async outcome => {
  const workspace = '10000000-0000-4000-8000-000000000001';
  const principal = '10000000-0000-4000-8000-000000000002';
  const path = '/api/v1/workspaces/' + workspace + '/balance';
  const authorization: string[] = [];
  const updated = pendingResponse();
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    if (new URL(String(input)).pathname !== path) return new Response('[]');
    authorization.push(new Headers(init?.headers).get('Authorization') ?? '');
    return authorization.length === 1 ? Response.json({ version: 0, balance: { availableUsd: 0 } }) : updated.promise;
  });
  const { scope } = createScope('synthetic-invitee', workspace, () => {}, new AbortController().signal);
  let firstUsageCommit: { text: string | null | undefined; reads: number } | undefined;
  const page = (name: string) => <DataScope scope={scope}>
    <Profiler id="engineer" onRender={() => {
      if (name === 'usage' && !firstUsageCommit) firstUsageCommit = {
        text: screen.queryByRole('region', { name: 'Current credit balance' })?.textContent,
        reads: authorization.length,
      };
    }}>
      <Engineer route={{ mode: 'user', workspace, page: name, args: [] }} principal={principal}/>
    </Profiler>
  </DataScope>;
  const view = render(page('overview'));
  await waitFor(() => expect(screen.getByText('Available credit').parentElement?.querySelector('strong')?.textContent).toBe('0'));
  expect(authorization).toEqual(['Bearer synthetic-invitee']);

  view.rerender(page('usage'));
  expect(firstUsageCommit?.reads).toBe(1);
  expect(firstUsageCommit?.text).toContain('Loading');
  expect(firstUsageCommit?.text).not.toContain('Available Usd');
  const panel = await screen.findByRole('region', { name: 'Current credit balance' });
  await waitFor(() => expect(authorization).toEqual(['Bearer synthetic-invitee', 'Bearer synthetic-invitee']));
  expect(within(panel).getByRole('status').textContent).toContain('Loading');
  expect(within(panel).queryByText('Available Usd')).toBeNull();

  if (outcome === 'successful') {
    await act(async () => updated.resolve(Response.json({ version: 1, balance: { availableUsd: 20 } })));
    expect((await within(panel).findByText('Available Usd')).nextElementSibling?.textContent).toBe('20');
  } else {
    await act(async () => updated.resolve(new Response(null, { status: 503 })));
    expect((await within(panel).findByRole('alert')).textContent).toContain('unavailable');
    expect(within(panel).queryByText('Available Usd')).toBeNull();
  }
});
