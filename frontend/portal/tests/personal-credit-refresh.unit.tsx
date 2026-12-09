import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import Engineer from '../src/pages/engineer';
import { createScope, DataScope } from '../src/session';
import { pendingResponse } from './pending-response';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

it('reads the current personal balance when moving directly from Overview to Usage in the same session', async () => {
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
  const page = (name: string) => <DataScope scope={scope}>
    <Engineer route={{ mode: 'user', workspace, page: name, args: [] }} principal={principal}/>
  </DataScope>;
  const view = render(page('overview'));
  await waitFor(() => expect(screen.getByText('Available credit').parentElement?.querySelector('strong')?.textContent).toBe('0'));
  expect(authorization).toEqual(['Bearer synthetic-invitee']);

  view.rerender(page('usage'));
  const panel = await screen.findByRole('region', { name: 'Current credit balance' });
  await waitFor(() => expect(authorization).toEqual(['Bearer synthetic-invitee', 'Bearer synthetic-invitee']));
  expect(within(panel).getByRole('status').textContent).toContain('Loading');
  expect(within(panel).queryByText('Available Usd')).toBeNull();

  await act(async () => updated.resolve(Response.json({ version: 1, balance: { availableUsd: 20 } })));
  expect((await within(panel).findByText('Available Usd')).nextElementSibling?.textContent).toBe('20');
});
