import { afterEach, expect, it, vi } from 'vitest';
import { bounded, record, scopedRequest } from '../src/api';

const endpoint = '/api/v1/session/workspaces';
const utf8 = new TextEncoder();
afterEach(() => vi.restoreAllMocks());

function privateRequest() {
  const denied = vi.fn();
  const decode = vi.fn(record);
  return { request: scopedRequest('synthetic-scope', new AbortController().signal, denied), denied, decode };
}

it('refuses invalid UTF-8 in a streamed field before invoking an application decoder', async () => {
  const cancelled = vi.fn();
  const chunks = [utf8.encode('{"entry":"synthetic-unparsed-'), new Uint8Array([0xf0, 0x9f]),
    new Uint8Array([0x41, 0x22, 0x7d])];
  const body = new ReadableStream<Uint8Array>({ pull(reader) {
    if (chunks.length) reader.enqueue(chunks.shift()!);
  }, cancel: cancelled }, { highWaterMark: 0 });
  const fetch = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(new Response(body))
    .mockResolvedValueOnce(Response.json({ entry: 'fresh' }));
  const scope = privateRequest();

  await expect(scope.request(endpoint, scope.decode)).rejects.toMatchObject({ status: 0,
    message: 'The request could not be completed. Verify current state before resubmitting.' });
  expect(scope.decode).not.toHaveBeenCalled();
  expect(scope.denied).not.toHaveBeenCalled();
  expect(cancelled).toHaveBeenCalledOnce();
  expect(body.locked).toBe(false);
  await expect(scope.request(endpoint, scope.decode)).resolves.toEqual({ entry: 'fresh' });
  expect(fetch).toHaveBeenCalledTimes(2);
  expect(scope.decode).toHaveBeenCalledTimes(1);
});

it('rejects an incomplete code point at EOF even when its prefix is a complete JSON object', async () => {
  const body = new ReadableStream<Uint8Array>({ start(reader) {
    reader.enqueue(utf8.encode('{"entry":"untrusted-prefix"}'));
    reader.enqueue(new Uint8Array([0xe2, 0x82]));
    reader.close();
  } });
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(body));
  const scope = privateRequest();

  await expect(scope.request(endpoint, scope.decode)).rejects.toMatchObject({ status: 0 });
  expect(scope.decode).not.toHaveBeenCalled();
  expect(scope.denied).not.toHaveBeenCalled();
  expect(body.locked).toBe(false);
});

it('enforces the actual accumulated byte bound without Content-Length and abandons unread data', async () => {
  const cancelled = vi.fn();
  const pulls = vi.fn();
  const chunks = [utf8.encode('"🙂'), utf8.encode('a'), utf8.encode('"')];
  const body = new ReadableStream<Uint8Array>({ pull(reader) {
    pulls();
    if (chunks.length) reader.enqueue(chunks.shift()!);
  }, cancel: cancelled }, { highWaterMark: 0 });
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(body));

  await expect(bounded(endpoint, {}, 5)).rejects.toMatchObject({ status: 0, message: 'Response exceeds the client limit.' });
  expect(pulls).toHaveBeenCalledTimes(2);
  expect(cancelled).toHaveBeenCalledOnce();
  expect(body.locked).toBe(false);
});

it('discards an unauthorized response body before pulling or decoding confidential data', async () => {
  const cancelled = vi.fn();
  const pulls = vi.fn();
  const body = new ReadableStream<Uint8Array>({ pull() { pulls(); }, cancel: cancelled }, { highWaterMark: 0 });
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(body, { status: 401 }));
  const scope = privateRequest();

  await expect(scope.request(endpoint, scope.decode)).rejects.toMatchObject({ status: 401 });
  expect(pulls).not.toHaveBeenCalled();
  expect(scope.decode).not.toHaveBeenCalled();
  expect(scope.denied).toHaveBeenCalledOnce();
  expect(cancelled).toHaveBeenCalledOnce();
});
