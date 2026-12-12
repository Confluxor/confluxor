// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { afterEach, expect, it, vi } from 'vitest';
import { bounded } from '../src/api';

const path = '/api/v1/workspaces/workspace/engineering/intents/00000000-0000-0000-0000-000000000001/execute';
afterEach(() => vi.restoreAllMocks());

it('shows safe next steps for the typed engineering capacity denial', async () => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response('sensitive fixture body', {
    status: 422, headers: { 'X-Confluxor-Engineering': 'capacity-required' },
  }));
  await expect(bounded(path, { method: 'POST' })).rejects.toMatchObject({
    status: 422, message: 'Verify the workspace member allowance and the deployment’s concurrency and token limits before trying again.',
  });
});

it('ignores capacity headers outside the exact execution action', async () => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response('ignored fixture body', {
    status: 422, headers: { 'X-Confluxor-Engineering': 'capacity-required' },
  }));
  await expect(bounded('/api/v1/observability/report')).rejects.toMatchObject({
    status: 422, message: 'The server denied this request. For a report, try a narrower UTC window or dimension.',
  });
});
