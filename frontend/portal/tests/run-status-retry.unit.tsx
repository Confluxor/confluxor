import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import Engineer from '../src/pages/engineer';
import { createScope, DataScope } from '../src/session';

const workspace = '00000000-0000-0000-0000-000000000001';
const task = '00000000-0000-0000-0000-000000000002';
const run = '00000000-0000-0000-0000-000000000003';
const principal = '00000000-0000-0000-0000-000000000004';
const path = '/api/v1/workspaces/' + workspace + '/backlog/' + task + '/runs/' + run;

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('restores run detail after a withheld snapshot without displaying stale execution evidence', async () => {
  const revisions = [
    Response.json({ id:run, task, revision:'source-1', mode:'Analyze', state:'AwaitingClarification' }),
    new Response(null, { status:409 }),
    Response.json({ id:run, task, revision:'source-1', mode:'Analyze', state:'Completed' }),
  ];
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async input =>
    new URL(String(input)).pathname === path ? revisions.shift()! : Response.json({}));
  const { scope } = createScope('local-fixture', workspace, vi.fn(), new AbortController().signal);
  render(<DataScope scope={scope}><Engineer principal={principal} route={{ mode:'user', workspace, page:'runs', args:[task, run] }}/></DataScope>);
  const refresh = () => within(screen.getByRole('region', { name:'Current execution' })).getByRole('button', { name:'Refresh status' });

  await screen.findByText('AwaitingClarification', { exact:true });
  fireEvent.click(refresh());
  await screen.findByText('Stale revision or conflicting state. Refresh and review the current record.');
  expect(screen.queryByText('AwaitingClarification', { exact:true })).toBeNull();
  expect(screen.queryByRole('button', { name:'Cancel run' })).toBeNull();
  expect(screen.queryByRole('button', { name:'Candidate & publication' })).toBeNull();
  fireEvent.click(refresh());

  await screen.findByText('Completed', { exact:true });
  expect(revisions).toHaveLength(0);
  expect(fetch.mock.calls.every(([, init]) => (init?.method ?? 'GET') === 'GET')).toBe(true);
});
