import { afterEach, expect, it, vi } from 'vitest';
import { record, scopedRequest } from '../src/api';

const resource = '/api/v1/identity';
const encoder = new TextEncoder();

afterEach(() => vi.restoreAllMocks());

it('discards a decoded prefix when its authority ends before a streamed response completes', async () => {
  const owner = new AbortController();
  const rejected = vi.fn();
  const decode = vi.fn(record);
  const cancelled = vi.fn();
  let finishBody!: () => void;
  let readingRest!: () => void;
  const bodyStarted = new Promise<void>(resolve => { readingRest = resolve; });
  let first = true;
  const body = new ReadableStream<Uint8Array>({
    pull(reader) {
      if (first) {
        first = false;
        reader.enqueue(encoder.encode('{"workspace":"reviewed-'));
      } else {
        finishBody = () => reader.enqueue(encoder.encode('owner"}'));
        readingRest();
      }
    },
    cancel: cancelled,
  }, { highWaterMark: 0 });
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(body));
  const request = scopedRequest('synthetic-owner', owner.signal, rejected);
  const result = request(resource, decode);
  await bodyStarted;
  owner.abort();
  const assertion = expect(result).rejects.toMatchObject({ name: 'AbortError' });
  finishBody();
  await assertion;
  expect(decode).not.toHaveBeenCalled();
  expect(rejected).not.toHaveBeenCalled();
  expect(cancelled).toHaveBeenCalledOnce();
});

it('keeps an obsolete 401 from closing a replacement session for the same resource', async () => {
  const first = new AbortController();
  const oldRejected = vi.fn();
  const newRejected = vi.fn();
  let releaseOld!: (response: Response) => void;
  const fetch = vi.spyOn(globalThis, 'fetch')
    .mockImplementationOnce(() => new Promise(resolve => { releaseOld = resolve; }))
    .mockResolvedValueOnce(new Response('{"workspace":"replacement"}'));

  const obsolete = scopedRequest('synthetic-old', first.signal, oldRejected)(resource, record);
  first.abort();
  const active = scopedRequest('synthetic-replacement', new AbortController().signal, newRejected);
  await expect(active(resource, record)).resolves.toEqual({ workspace: 'replacement' });
  const assertion = expect(obsolete).rejects.toMatchObject({ status: 401 });
  releaseOld(new Response('{}', { status: 401 }));
  await assertion;
  expect(oldRejected).not.toHaveBeenCalled();
  expect(newRejected).not.toHaveBeenCalled();
  expect(fetch.mock.calls.map(([, options]) => new Headers(options?.headers).get('Authorization')))
    .toEqual(['Bearer synthetic-old', 'Bearer synthetic-replacement']);
});

it('preserves a multibyte identifier split at a UTF-8 continuation byte in the current session', async () => {
  const bytes = encoder.encode('{"displayName":"alpha🙂beta"}');
  const split = bytes.indexOf(0xf0) + 2;
  const body = new ReadableStream<Uint8Array>({
    start(reader) {
      reader.enqueue(bytes.slice(0, split));
      reader.enqueue(bytes.slice(split));
      reader.close();
    },
  });
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(body));
  const request = scopedRequest('synthetic-current', new AbortController().signal, vi.fn());
  await expect(request(resource, record)).resolves.toEqual({ displayName: 'alpha🙂beta' });
});
