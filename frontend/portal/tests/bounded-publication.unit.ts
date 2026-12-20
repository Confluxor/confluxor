import { expect, it, vi } from 'vitest';
import { ApiError, record, scopedRequest } from '../src/api';

const workspace = '00000000-0000-0000-0000-000000000001';
const task = '00000000-0000-0000-0000-000000000002';
const run = '00000000-0000-0000-0000-000000000003';
const publication = '/api/v1/workspaces/' + workspace + '/backlog/' + task + '/runs/' + run + '/candidate/publication';
const exact = publication + '/' + 'A'.repeat(64);

it('extends only exact draft publish and reconcile requests on a same-origin hosted console', async () => {
  const timeout = vi.spyOn(AbortSignal, 'timeout');
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => new Response('{}'));
  try {
    const request = scopedRequest('fixture', new AbortController().signal, vi.fn());
    await request(exact + '/publish', record, { method: 'POST' });
    await request(exact + '/reconcile', record, { method: 'POST' });
    await request(exact + '/approve', record, { method: 'POST' });
    await request(exact + '/publish', record);
    await request(exact + '/reconcile?extra=1', record, { method: 'POST' });
    await request(exact + '/publish', record, { method: 'POST', body: {} });
    await request(publication + '/' + 'A'.repeat(63) + '/publish', record, { method: 'POST' });
    await request(exact.replace(run, 'not-a-run') + '/reconcile', record, { method: 'POST' });
    await request(exact + '/publish/extra', record, { method: 'POST' });
    await expect(request('https://other.invalid' + exact + '/publish', record, { method: 'POST' })).rejects.toBeInstanceOf(ApiError);
    expect(timeout.mock.calls).toEqual([[150_000], [150_000], ...Array.from({ length: 7 }, () => [15_000])]);
    expect(fetch).toHaveBeenCalledTimes(9);
  } finally {
    timeout.mockRestore();
    fetch.mockRestore();
  }
});

it('leaves uncertain publication available for one explicit reconciliation without resending the mutation', async () => {
  const fetch = vi.spyOn(globalThis, 'fetch')
    .mockImplementationOnce(async () => Response.json({ state: 'Retry' }, { status: 503 }))
    .mockImplementationOnce(async () => Response.json({ state: 'Published' }));
  try {
    const request = scopedRequest('fixture', new AbortController().signal, vi.fn());
    await expect(request(exact + '/publish', record, { method: 'POST' })).rejects.toMatchObject({ status: 503 });
    expect(fetch).toHaveBeenCalledTimes(1);
    await expect(request(exact + '/reconcile', record, { method: 'POST' })).resolves.toEqual({ state: 'Published' });
    expect(fetch.mock.calls.map(([url, init]) => [new URL(String(url)).pathname, init?.method, init?.body])).toEqual([
      [exact + '/publish', 'POST', undefined],
      [exact + '/reconcile', 'POST', undefined],
    ]);
  } finally {
    fetch.mockRestore();
  }
});

it('reports a validated observed base commit only for a draft publication conflict', async () => {
  const tip = 'a'.repeat(40);
  const response = (commit: string) => Response.json({ state: 'Conflict' }, { status: 409, headers: {
    'X-Confluxor-Engineering': 'base-advanced', 'X-Confluxor-Observed-Base': commit,
  } });
  const fetch = vi.spyOn(globalThis, 'fetch')
    .mockImplementationOnce(async () => response(tip))
    .mockImplementationOnce(async () => response('unvalidated text'))
    .mockImplementationOnce(async () => response(tip));
  try {
    const request = scopedRequest('fixture', new AbortController().signal, vi.fn());
    await expect(request(exact + '/publish', record, { method: 'POST' })).rejects.toMatchObject({ status: 409,
      message: `The target branch advanced to ${tip}. Confluxor stopped publication.` });
    await expect(request(exact + '/publish', record, { method: 'POST' })).rejects.toMatchObject({
      message: 'The target branch changed. Confluxor stopped publication.' });
    await expect(request(exact + '/reconcile', record, { method: 'POST' })).rejects.toMatchObject({
      message: 'Stale revision or conflicting state. Refresh and review the current record.' });
  } finally {
    fetch.mockRestore();
  }
});
