import { afterEach, expect, test, vi } from 'vitest';
import { ApiError } from '../src/api';
import { ScopedRead, ScopedReads } from '../src/scope-reads';

function deferred<T>() {
  let finish!: (value: T) => void;
  const promise = new Promise<T>(resolve => { finish = resolve; });
  return { promise, finish };
}

afterEach(() => vi.restoreAllMocks());

test('a strict reader cannot borrow a permissive result or authorize an edit on rejected refresh', async () => {
  const scope = new ScopedReads(new AbortController().signal);
  const loose = new ScopedRead(scope, async () => 'visible for the first view');
  const strict = new ScopedRead(scope, async () => { throw new ApiError(403); });
  const detachLoose = loose.subscribe(() => undefined);
  const detachStrict = strict.subscribe(() => undefined);
  try {
    await loose.refetch({ throwOnError: true });
    await expect(strict.refetch({ throwOnError: true })).rejects.toMatchObject({ status: 403 });
    expect(loose.snapshot().data).toBe('visible for the first view');
    expect(strict.snapshot()).toMatchObject({ data: undefined, error: { status: 403 } });
  } finally {
    detachLoose();
    detachStrict();
  }
});

test('mutation cancels every old read before new fetches and discards a late response', async () => {
  const scope = new ScopedReads(new AbortController().signal);
  const old = [deferred<string>(), deferred<string>()];
  const signals: AbortSignal[] = [];
  const statesAtRestart: boolean[][] = [];
  const readers = old.map((response, index) => {
    let first = true;
    return new ScopedRead(scope, async signal => {
      if (!first) {
        statesAtRestart.push(signals.map(value => value.aborted));
        return 'fresh ' + index;
      }
      first = false;
      signals.push(signal);
      return response.promise;
    });
  });
  const detach = readers.map(read => read.subscribe(() => undefined));
  try {
    scope.invalidate();
    expect(statesAtRestart).toEqual([[true, true], [true, true]]);
    old.forEach(response => response.finish('superseded'));
    await vi.waitFor(() => expect(readers.map(read => read.snapshot().data)).toEqual(['fresh 0', 'fresh 1']));
  } finally {
    detach.forEach(stop => stop());
  }
});

test('offline startup waits for reconnect and each scope abort withholds even a settled snapshot', async () => {
  let online = false;
  vi.spyOn(navigator, 'onLine', 'get').mockImplementation(() => online);
  const lifetime = new AbortController();
  const scope = new ScopedReads(lifetime.signal);
  const fetch = vi.fn(async () => 'owned data');
  const read = new ScopedRead(scope, fetch);
  const detach = read.subscribe(() => undefined);
  try {
    expect(fetch).not.toHaveBeenCalled();
    expect(read.snapshot().isPending).toBe(true);
    online = true;
    scope.online();
    await vi.waitFor(() => expect(read.snapshot().data).toBe('owned data'));
    expect(fetch).toHaveBeenCalledTimes(1);
    lifetime.abort();
    expect(read.snapshot()).toMatchObject({ isPending: true, error: null });
    expect(read.snapshot().data).toBeUndefined();
  } finally {
    detach();
  }
});

test('a detached reader cannot retain a response through a StrictMode-style replay', async () => {
  const scope = new ScopedReads(new AbortController().signal);
  const first = deferred<string>();
  let previous: AbortSignal | undefined;
  const fetch = vi.fn(async (signal: AbortSignal) => {
    if (!previous) { previous = signal; return first.promise; }
    return 'current mount';
  });
  const read = new ScopedRead(scope, fetch);
  const detachFirst = read.subscribe(() => undefined);
  detachFirst();
  const detachNext = read.subscribe(() => undefined);
  try {
    expect(previous?.aborted).toBe(true);
    first.finish('unmounted private response');
    await vi.waitFor(() => expect(read.snapshot().data).toBe('current mount'));
    expect(scope.active.size).toBe(1);
  } finally {
    detachNext();
    expect(scope.active.size).toBe(0);
  }
});
