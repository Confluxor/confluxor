export type Json = null | boolean | number | string | Json[] | Row;
export type Row = { [key: string]: Json };
export type Decoder<T> = (value: unknown) => T;
export const uuid = (value: unknown): value is string =>
  typeof value === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(value) &&
  value !== '00000000-0000-0000-0000-000000000000';
export const digest = (value: unknown): value is string =>
  typeof value === 'string' && /^[a-f0-9]{64}$/i.test(value);
export const utcTimestamp = (value: unknown): value is string =>
  typeof value === 'string' && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(value) &&
  Number.isFinite(Date.parse(value));
export const sameId = (first: unknown, second: unknown) =>
  uuid(first) && uuid(second) && first.toLowerCase() === second.toLowerCase();
export const record = (value: unknown): Row => {
  if (value === null || typeof value !== 'object' || Array.isArray(value)) throw new ApiError(0, 'Invalid response structure.');
  return value as Row;
};
export const rows = (value: unknown): Row[] => {
  if (!Array.isArray(value) || value.length > 2_000) throw new ApiError(0, 'Invalid response list.');
  return value.map(record);
};
export const object = (value: unknown): Row | undefined =>
  value && typeof value === 'object' && !Array.isArray(value) ? value as Row : undefined;
export const text = (value: unknown) => typeof value === 'string' ? value : '';
export const metric = (value: unknown) => typeof value === 'number' && Number.isFinite(value) ? value : null;
export const version = (value: unknown): value is number =>
  typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
export const query = (values: Record<string, string | number | boolean | undefined>) => {
  const parameters = new URLSearchParams();
  for (const [key, value] of Object.entries(values)) if (value !== undefined) parameters.set(key, String(value));
  return parameters.size ? '?' + parameters.toString() : '';
};
export function id(value: unknown): string {
  if (!uuid(value)) throw new ApiError(0, 'The selected record has no valid identity.');
  return value.toLowerCase();
}
export const workspacePath = (workspace: string) => '/api/v1/workspaces/' + id(workspace);
export const runPath = (workspace: string, task: string, run: string) =>
  workspacePath(workspace) + '/backlog/' + id(task) + '/runs/' + id(run);

const errors: Record<number, string> = {
  400: 'The server rejected this input.',
  401: 'Session expired or credentials rejected. Sign in again.',
  403: 'Permission denied by the server.',
  404: 'The record is unavailable in this scope or the feature is disabled.',
  409: 'Stale revision or conflicting state. Refresh and review the current record.',
  422: 'The server denied this request. For a report, try a narrower UTC window or dimension.',
  429: 'Service capacity reached. Wait before refreshing.',
  503: 'The service or outcome is unavailable. Verify current state before resubmitting.',
};
export class ApiError extends Error {
  constructor(readonly status: number, message = errors[status] ?? 'Request unavailable.', readonly reasonCode?: string) { super(message); }
}

export const accessDenied = (error: unknown) => error instanceof ApiError && [401, 403, 404].includes(error.status);

export async function bounded(url: string | URL, init: RequestInit = {}, maxBytes = 1_048_576, timeoutMs = 15_000) {
  const signal = AbortSignal.any([AbortSignal.timeout(timeoutMs), ...(init.signal ? [init.signal] : [])]);
  const response = await fetch(url, {
    ...init, signal, redirect: 'error', credentials: 'omit', cache: 'no-store', referrerPolicy: 'no-referrer',
  });
  if (!response.ok) {
    void response.body?.cancel().catch(() => undefined);
    if (response.status === 409 && init.method === 'POST' &&
        /\/candidate\/publication\/[a-f0-9]{64}\/publish$/i.test(new URL(url, location.origin).pathname) &&
        response.headers.get('X-Confluxor-Engineering') === 'base-advanced') {
      const tip = response.headers.get('X-Confluxor-Observed-Base');
      if (tip && /^(?:[a-f0-9]{40}|[a-f0-9]{64})$/.test(tip))
        throw new ApiError(409, `The target branch advanced to ${tip}. Confluxor stopped publication.`, 'BaseAdvanced');
      throw new ApiError(409, 'The target branch changed. Confluxor stopped publication.', 'BaseAdvanced');
    }
    if ([409, 503].includes(response.status) && init.method === 'POST' &&
        /\/candidate\/publication\/[a-f0-9]{64}\/(?:approve|publish)$/i.test(new URL(url, location.origin).pathname)) {
      const issue = response.headers.get('X-Confluxor-Engineering');
      if (response.status === 409 && issue === 'issue-changed')
        throw new ApiError(409, 'The issue changed on GitHub after the review. Review the change, sync it, then request a new Build.', 'IssueChanged');
      if (response.status === 503 && issue === 'issue-unavailable')
        throw new ApiError(503, 'The issue could not be checked on GitHub, so Confluxor stopped. Reload the page, then try again.', 'IssueUnavailable');
    }
    if (response.status === 422 && init.method === 'POST' &&
        /\/engineering\/intents\/[0-9a-f-]+\/execute$/i.test(new URL(url, location.origin).pathname) &&
        response.headers.get('X-Confluxor-Engineering') === 'capacity-required')
      throw new ApiError(422, 'Verify the workspace member allowance and the deployment’s concurrency and token limits before trying again.');
    if (response.status === 422 && init.method === 'POST' &&
        /\/engineering\/intents\/[0-9a-f-]+\/execute$/i.test(new URL(url, location.origin).pathname))
      throw new ApiError(422, 'The server refused this Build. A failing check is the usual cause; review the check command you set up.');
    if (response.status === 409 && init.method === 'POST' &&
        /\/engineering\/intents$/i.test(new URL(url, location.origin).pathname) &&
        response.headers.get('X-Confluxor-Engineering') === 'issue-text-too-long')
      throw new ApiError(409, 'This issue’s text is over the 8,192-byte build limit. Shorten or split the issue, sync it, then request the build again.', 'InputLimitExceeded');
    throw new ApiError(response.status);
  }
  if (Number(response.headers.get('content-length')) > maxBytes) {
    void response.body?.cancel().catch(() => undefined);
    throw new ApiError(0, 'Response exceeds the client limit.');
  }
  const reader = response.body?.getReader();
  let body = '';
  let size = 0;
  const decoder = new TextDecoder('utf-8', { fatal: true });
  try {
    if (reader) {
      for (;;) {
        signal.throwIfAborted();
        const chunk = await reader.read();
        if (chunk.done) break;
        size += chunk.value.byteLength;
        if (size > maxBytes) throw new ApiError(0, 'Response exceeds the client limit.');
        body += decoder.decode(chunk.value, { stream: true });
      }
      body += decoder.decode();
    }
    signal.throwIfAborted();
    return { body, status: response.status };
  } catch (error) {
    void reader?.cancel().catch(() => undefined);
    throw error;
  } finally {
    reader?.releaseLock();
  }
}

export function parse(body: string): unknown {
  try { return body ? JSON.parse(body) as unknown : null; }
  catch { throw new ApiError(0, 'The service returned invalid JSON.'); }
}
export type Request = <T>(path: string, decode: Decoder<T>, options?: {
  signal?: AbortSignal; method?: 'GET' | 'POST' | 'PUT'; body?: Row; public?: boolean;
}) => Promise<T>;

export function scopedRequest(secret: string, lifetime: AbortSignal, rejected: () => void): Request {
  const pending: Array<() => void> = [];
  let running = 0;
  return async (path, decode, options = {}) => {
    const url = new URL(path, location.origin);
    if (url.origin !== location.origin || url.username || url.password ||
      !(url.pathname.startsWith('/api/v1/') || /^\/health\/[a-z-]+$/.test(url.pathname))) {
      throw new ApiError(0, 'This request is outside the management API.');
    }
    const signal = options.signal ? AbortSignal.any([lifetime, options.signal]) : lifetime;
    signal.throwIfAborted();
    if (running < 4) running++;
    else if (pending.length >= 16) throw new ApiError(429);
    else await new Promise<void>((resolve, reject) => {
      const resume = () => { signal.removeEventListener('abort', abort); resolve(); };
      const abort = () => {
        const index = pending.indexOf(resume);
        if (index >= 0) pending.splice(index, 1);
        reject(signal.reason);
      };
      pending.push(resume);
      signal.addEventListener('abort', abort, { once: true });
    });
    try {
      signal.throwIfAborted();
      const headers = new Headers({ Accept: 'application/json' });
      if (!options.public && secret) headers.set('Authorization', 'Bearer ' + secret);
      if (options.body !== undefined) headers.set('Content-Type', 'application/json');
      const privateBuild = options.method === 'POST' && !url.search &&
        ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname) &&
        /^\/api\/v1\/workspaces\/[0-9a-f-]{36}\/engineering\/intents\/[0-9a-f-]{36}\/execute$/i.test(url.pathname);
      const draft = options.method === 'POST' && options.body === undefined && !url.search &&
        /^\/api\/v1\/workspaces\/([^/]+)\/backlog\/([^/]+)\/runs\/([^/]+)\/candidate\/publication\/[a-f0-9]{64}\/(?:publish|reconcile)$/i.exec(url.pathname);
      const extendedDeadline = privateBuild || (draft && uuid(draft[1]) && uuid(draft[2]) && uuid(draft[3]));
      const result = await bounded(url, { signal, headers, method: options.method, body: options.body && JSON.stringify(options.body) },
        undefined, extendedDeadline ? 150_000 : undefined);
      signal.throwIfAborted();
      return decode(parse(result.body));
    } catch (error) {
      if (!signal.aborted && error instanceof ApiError && error.status === 401 && !options.public) rejected();
      if (error instanceof ApiError || signal.aborted) throw error;
      if (error instanceof DOMException && error.name === 'TimeoutError') throw new ApiError(0, 'Request timed out. Verify current state before resubmitting.');
      throw new ApiError(0, 'The request could not be completed. Verify current state before resubmitting.');
    } finally {
      const next = pending.shift();
      if (next) next();
      else running--;
    }
  };
}
