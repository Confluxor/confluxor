import { describe, expect, it, vi } from 'vitest';
import { ApiError, bounded, id, parse, query, record, rows, scopedRequest } from '../src/api';
import { callbackCode, membership, principal } from '../src/auth';
import { reviewed } from '../src/pages/engineering-review';
import { elapsed, graphLayout } from '../src/pages/execution';
import { monetary } from '../src/pages/financial';
import { operational, validWindow } from '../src/pages/data';
import { reportEnvelope, weeks } from '../src/pages/reports';
import { href, route } from '../src/routes';

const W = '00000000-0000-0000-0000-000000000001';
const T = '00000000-0000-0000-0000-000000000002';
const R = '00000000-0000-0000-0000-000000000003';
const H = 'a'.repeat(64);
const REVI = 'trusted source revision';

describe('scope and verified identity', () => {
  it('parses direct namespaces without deriving authority from them', () => {
    expect(route(new URL(href('admin', W, 'members'), location.origin))).toEqual({ mode: 'admin', workspace: W, page: 'members', args: [] });
    expect(route(new URL('/console/platform/operations', location.origin))).toEqual({ mode:'admin', workspace:'', page:'overview', args:[] });
    expect(route(new URL('/console/workspace/' + W + '/members', location.origin)).mode).toBe('admin');
    expect(route(new URL('/console/engineer/' + W + '/tasks', location.origin)).mode).toBe('user');
    expect(route(new URL('/console/unknown/' + W, location.origin)).workspace).toBe('');
    expect(route(new URL(href('user', W, 'runs', T, R), location.origin)).args).toEqual([T,R]);
  });
  it('checks exact membership identity and status and refuses crafted roles', () => {
    const active = { workspace: W, principal: T, status: 1, role: 1, revision: 2 };
    expect(membership(active,W,T)).toMatchObject({ active: true, administrator: true, revision: 2 });
    expect(membership({ ...active, status: 'Invited', role: 'Engineer' }, W,T)).toMatchObject({ active: false, administrator: false });
    for (const invalid of [{ role: 'platform-admin' }, { status: 2 }, { revision: 2.5 }, { workspace: R }, { principal: R }]) {
      expect(() => membership({ ...active, ...invalid }, W,T)).toThrow(ApiError);
    }
    expect(principal({ principalId: T })).toBe(T);
    expect(() => principal({ principalId: 'admin' })).toThrow();
  });
  it('requires matching origin, popup, state and bounded code', () => {
    const popup = {} as Window;
    const message = { origin: 'https://console.test', source: popup, data: { kind: 'orchestrix-console-code', state: H, code: 'code' } } as MessageEvent;
    expect(callbackCode(message, message.origin, popup, H)).toBe('code');
    expect(callbackCode(message, 'https://untrusted.test', popup, H)).toBeNull();
    expect(callbackCode(message, message.origin, {} as Window, H)).toBeNull();
    expect(callbackCode(message, message.origin, popup, 'wrong')).toBeNull();
    expect(callbackCode({ ...message, data: { ...message.data, code: 'x'.repeat(4097) } }, message.origin, popup, H)).toBeNull();
  });
});

describe('bounded API transport', () => {
  it('refuses credential forwarding and rejects stale requests after a scope abort', async () => {
    const fetch = vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response('{"ok":true}'));
    try {
      const scope = new AbortController();
      const rejected = vi.fn();
      const request = scopedRequest('synthetic', scope.signal, rejected);
      await expect(request('https://untrusted.test/api/v1/tasks/test', record)).rejects.toThrow('outside');
      expect(fetch).not.toHaveBeenCalled();
      await expect(request('/api/v1/identity', record)).resolves.toEqual({ ok:true });
      const [,options] = fetch.mock.calls[0]!;
      expect(options).toMatchObject({ redirect: 'error', credentials: 'omit', cache: 'no-store' });
      expect((options?.headers as Headers).get('Authorization')).toBe('Bearer synthetic');
      fetch.mockImplementationOnce(async () => { scope.abort(); return new Response('{"secret":"old"}'); });
      await expect(request('/api/v1/identity', record)).rejects.toMatchObject({ name: 'AbortError' });
      await expect(request('/api/v1/identity', record)).rejects.toMatchObject({ name: 'AbortError' });
      expect(rejected).not.toHaveBeenCalled();
    } finally { fetch.mockRestore(); }
  });
  it('bounds streamed bytes and handles error and malformed bodies', async () => {
    const fetch = vi.spyOn(globalThis, 'fetch');
    try {
      fetch.mockResolvedValueOnce(new Response('x', { headers: { 'Content-Length': '2000' } }));
      await expect(bounded('/api/v1/identity', {}, 8)).rejects.toThrow('exceeds');
      fetch.mockResolvedValueOnce(new Response('123456789'));
      await expect(bounded('/api/v1/identity', {}, 8)).rejects.toThrow('exceeds');
      fetch.mockResolvedValueOnce(new Response('', { status: 401 }));
      const rejected = vi.fn();
      const request = scopedRequest('synthetic', new AbortController().signal, rejected);
      await expect(request('/api/v1/identity', record)).rejects.toMatchObject({ status: 401 });
      expect(rejected).toHaveBeenCalledOnce();
      fetch.mockResolvedValueOnce(new Response('', { status: 503 }));
      await expect(request('/health/ready', record, { public:true })).rejects.toMatchObject({ status: 503 });
      expect(rejected).toHaveBeenCalledOnce();
      fetch.mockResolvedValueOnce(new Response('{"broken'));
      await expect(request('/api/v1/identity', record)).rejects.toThrow('invalid JSON');
      fetch.mockRejectedValueOnce(new TypeError('network details'));
      await expect(request('/api/v1/identity', record)).rejects.toThrow('request could not be completed');
      expect(() => parse('oops')).toThrow('invalid JSON');
      expect(() => record([])).toThrow();
      expect(() => rows([null])).toThrow();
      expect(() => id('latest')).toThrow();
      expect(query({ workspace: W, container: 'owner/repo', absent: undefined })).toBe('?workspace=' + W + '&container=owner%2Frepo');
    } finally { fetch.mockRestore(); }
  });
  it('limits requests to four in flight and removes canceled work from the queue', async () => {
    const release: Array<() => void> = [];
    const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(() =>
      new Promise(resolve => release.push(() => resolve(new Response('{}')))));
    try {
      const controller = new AbortController();
      const request = scopedRequest('synthetic', new AbortController().signal, vi.fn());
      const first = Array.from({ length: 4 }, () => request('/api/v1/identity', record));
      const canceled = request('/api/v1/identity', record, { signal: controller.signal });
      const next = request('/api/v1/identity', record);
      expect(fetch).toHaveBeenCalledTimes(4);
      controller.abort();
      await expect(canceled).rejects.toMatchObject({ name: 'AbortError' });
      release[0]!();
      await first[0];
      await vi.waitFor(() => expect(fetch).toHaveBeenCalledTimes(5));
      release.slice(1).forEach(finish => finish());
      await Promise.all([...first, next]);
    } finally { fetch.mockRestore(); }
  });
});

describe('presentation and exact review', () => {
  it('matches the exact workspace, task, run, source revision, diff, report and base', () => {
    const selection = { workspace: W, task: T, run: R, revision: REVI };
    const changes = { evidence: { run: R, taskRevision: REVI, diffDigest: H, baseRevisions: { repo: 'commit' } }, reportDigest: H };
    const publication = { digest: H, manifest: { ...selection, taskRevision: REVI, diffDigest: H, reportDigest: H, git: { repositoryKey: 'repo', baseCommit: 'commit' } } };
    expect(reviewed(changes, publication, selection)).toBe(true);
    for (const change of [{ task: W }, { workspace: T }, { run: T }, { taskRevision: 'other' }, { diffDigest: 'b'.repeat(64) }, { reportDigest: 'b'.repeat(64) }, { git: { repositoryKey: 'repo', baseCommit: 'other' } }]) {
      expect(reviewed(changes, { ...publication, manifest: { ...publication.manifest, ...change } }, selection)).toBe(false);
    }
  });
  it('keeps timing independent from overlapping stages', () => {
    const stages = [{ role:'review', prerequisites:['author'] }, { role:'checks', prerequisites:['author'] }, { role:'author', prerequisites:[] }];
    expect(graphLayout(stages).map(node => node.x)).toEqual([186,186,18]);
    expect(elapsed({ elapsedMs: 120, timings: [{ elapsedMs: 100 }, { elapsedMs: 100 }] })).toBe(120);
    expect(elapsed({ timings: [{ elapsedMs: 100 }] })).toBeNull();
  });
  it('refuses precision loss and invalid calendar windows', () => {
    expect(monetary('02.125000')).toBe(2.125);
    expect(monetary('9000000000000.100001')).toBeNull();
    expect(monetary('-1')).toBeNull();
    expect(validWindow('2026-02-30','2026-03-10')).toBe(false);
    expect(validWindow('2026-01-01','2026-02-02')).toBe(false);
    expect(validWindow('2026-01-01','2026-02-01')).toBe(true);
    expect(weeks('2026-12-07')).toEqual(['2026-11-16','2026-11-23','2026-11-30','2026-12-07']);
  });
  it('rejects an envelope for the wrong workspace and discards suppressed payload fields', () => {
    const from = '2026-12-01', until = '2026-12-08';
    expect(() => operational({ version:1, workspace:T, view:'financial', fromUtc:from, untilUtc:until, data:{} }, W,'financial',{from,until})).toThrow();
    const suppressed = reportEnvelope({ state:'suppressed', scope:'aggregate', subject:null, report:null, inferredCount:72 }, W,'aggregate','2026-12-07');
    expect(suppressed).toEqual({ state:'suppressed', scope:'aggregate', report:null, week:'2026-12-07' });
    expect(() => reportEnvelope({ state:'suppressed', scope:'aggregate', subject:null, report:{ inferredCount:72 } }, W,'aggregate','2026-12-07')).toThrow();
  });
});
