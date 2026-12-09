import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope, useRead } from '../src/session';
import { record } from '../src/api';

const workspace = '00000000-0000-0000-0000-000000000001';
const path = '/api/v1/workspaces/' + workspace + '/observability/execution';
const respond = (status: number, body = {}) => new Response(JSON.stringify(body), { status });
afterEach(() => { cleanup(); vi.useRealTimers(); vi.restoreAllMocks(); });

function Projection({ publicRead = false }: { publicRead?: boolean }) {
  const evidence = useRead(publicRead ? '/health/ready' : path, record, { poll:1_000, public:publicRead });
  return <p>{evidence.error?.message ?? String(evidence.data?.state ?? 'Awaiting evidence')}</p>;
}

async function advance(ms: number) {
  await act(async () => { await vi.advanceTimersByTimeAsync(ms); });
}

it.each([
  { status:200, wait:30_000 },
  { status:503, wait:120_000 },
  { status:429, wait:300_000 },
])('polls at the bounded interval after status $status', async ({ status, wait }) => {
  vi.useFakeTimers();
  vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
  const fetch = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(respond(status, { state:'Current' }))
    .mockImplementation(async () => respond(200, { state:'Refreshed' }));
  const scope = createScope('test-bearer', workspace, vi.fn(), new AbortController().signal);
  render(<DataScope scope={scope.scope}><Projection/></DataScope>);
  await advance(5);
  expect(fetch).toHaveBeenCalledTimes(1);
  await advance(wait - 20);
  expect(fetch).toHaveBeenCalledTimes(1);
  await advance(25);
  expect(fetch).toHaveBeenCalledTimes(2);
  expect(screen.getByText('Refreshed')).toBeTruthy();
});

it.each([401,403,404])('stops polling denied data after status %i and preserves the denial boundary', async status => {
  vi.useFakeTimers();
  const rejected = vi.fn();
  const verify = vi.fn(async () => undefined);
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => respond(status));
  const scope = createScope('test-bearer', workspace, rejected, new AbortController().signal);
  scope.scope.verify = verify;
  render(<DataScope scope={scope.scope}><Projection/></DataScope>);
  await advance(360_000);
  expect(fetch).toHaveBeenCalledTimes(1);
  expect(rejected).toHaveBeenCalledTimes(status === 401 ? 1 : 0);
  expect(verify).toHaveBeenCalledTimes(status === 401 ? 0 : 1);
});

it('sends no credential to public readiness and leaves the signed-in session intact on refusal', async () => {
  vi.useFakeTimers();
  const rejected = vi.fn();
  const fetch = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(respond(401));
  const scope = createScope('test-bearer', workspace, rejected, new AbortController().signal);
  render(<DataScope scope={scope.scope}><Projection publicRead/></DataScope>);
  await advance(30);
  expect(new Headers(fetch.mock.calls[0]?.[1]?.headers).has('authorization')).toBe(false);
  expect(rejected).not.toHaveBeenCalled();
});

it('cancels scheduled polling on visibility loss and drops a response that arrives afterwards', async () => {
  let visible = true;
  let release: ((r: Response) => void) | undefined;
  vi.useFakeTimers();
  vi.spyOn(document, 'hidden', 'get').mockImplementation(() => !visible);
  vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visible ? 'visible' : 'hidden');
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(() => new Promise(resolve => { release = resolve; }));
  const scope = createScope('test-bearer', workspace, vi.fn(), new AbortController().signal);
  render(<DataScope scope={scope.scope}><Projection/></DataScope>);
  await advance(5);
  expect(fetch).toHaveBeenCalledTimes(1);
  visible = false;
  fireEvent(document, new Event('visibilitychange'));
  expect(fetch.mock.calls[0]?.[1]?.signal?.aborted).toBe(true);
  release?.(respond(200, { state:'Late hidden data' }));
  await advance(30_001);
  expect(screen.queryByText('Late hidden data')).toBeNull();
  expect(fetch).toHaveBeenCalledTimes(1);
});
