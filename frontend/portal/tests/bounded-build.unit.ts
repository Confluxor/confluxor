// @vitest-environment-options {"url":"https://127.0.0.1/"}
import { expect, it, vi } from 'vitest';
import { record, scopedRequest } from '../src/api';

it('gives sealed local Build execution time to verify while bounding other requests', async () => {
  const timeout = vi.spyOn(AbortSignal, 'timeout');
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => new Response('{}'));
  try {
    const workspace = '00000000-0000-0000-0000-000000000001';
    const operation = '00000000-0000-0000-0000-000000000002';
    const intent = `/api/v1/workspaces/${workspace}/engineering/intents/${operation}`;
    const request = scopedRequest('fixture', new AbortController().signal, vi.fn());
    await request(intent + '/execute', record, { method: 'POST' });
    await request(intent + '/candidate', record);
    await request(intent + '/execute?not-supported=1', record, { method: 'POST' });
    await request(intent + '/execute', record);
    expect(timeout.mock.calls).toEqual([[150_000], [15_000], [15_000], [15_000]]);
  } finally {
    timeout.mockRestore();
    fetch.mockRestore();
  }
});
