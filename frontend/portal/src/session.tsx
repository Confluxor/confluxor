import { createContext, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore, type ReactNode } from 'react';
import { ScopedRead, ScopedReads } from './scope-reads';
import { ApiError, type Decoder, type Request, scopedRequest, workspacePath } from './api';

type Scope = { request: Request; generation: number; workspace: string; verify?: () => Promise<void>; signal: AbortSignal };
const DataContext = createContext<{ scope: Scope; client: ScopedReads } | null>(null);
let generation = 0;
export function createScope(secret: string, workspace: string, rejected: () => void, lifetime: AbortSignal) {
  const controller = new AbortController();
  const signal = AbortSignal.any([controller.signal, lifetime]);
  const scope: Scope = { request: scopedRequest(secret, signal, rejected), workspace, generation: ++generation, signal };
  return { scope, dispose: () => controller.abort() };
}

export function DataScope({ scope, children }: { scope: Scope; children: ReactNode }) {
  const client = useMemo(() => new ScopedReads(scope.signal), [scope]);
  useEffect(() => {
    scope.signal.addEventListener('abort', client.clear, { once: true });
    document.addEventListener('visibilitychange', client.visibility);
    window.addEventListener('online', client.online);
    return () => {
      scope.signal.removeEventListener('abort', client.clear);
      document.removeEventListener('visibilitychange', client.visibility);
      window.removeEventListener('online', client.online);
      client.clear();
    };
  }, [client, scope]);
  return <DataContext.Provider value={{ scope, client }}>{children}</DataContext.Provider>;
}
function useScopedData() {
  const data = useContext(DataContext);
  if (!data) throw new Error('Missing authority scope');
  return data;
}
export const useScope = () => useScopedData().scope;
export function useRead<T>(path: string | null, decode: Decoder<T>,
  options: { poll?: number; public?: boolean } = {}) {
  const { scope, client } = useScopedData();
  const { public: publicRead, poll } = options;
  const selectedDecoder = useRef(decode);
  useLayoutEffect(() => { selectedDecoder.current = decode; }, [decode]);
  // Each reader gets its own decoder and snapshot, even when another view reads the same URL.
  const read = useMemo(() => new ScopedRead<T>(client, path === null ? null : async signal => {
    try { return await scope.request(path, selectedDecoder.current, { signal, public: publicRead }); }
    catch (error) {
      if (!signal.aborted && error instanceof ApiError && [403, 404].includes(error.status)) await scope.verify?.();
      throw error;
    }
  }), [client, scope, path, publicRead]);
  useLayoutEffect(() => read.setPoll(poll), [read, poll]);
  const state = useSyncExternalStore(read.subscribe, read.snapshot);
  return { ...state, refetch: read.refetch };
}
export const useWorkspace = () => workspacePath(useScope().workspace);
export function useAction<T>(refresh = true) {
  const { scope, client } = useScopedData();
  const lock = useRef(false);
  const active = useRef<AbortController | null>(null);
  const [state, setState] = useState<{ busy: boolean; error?: Error; result?: T }>({ busy: false });
  useEffect(() => () => active.current?.abort(), []);
  async function run(operation: (request: Request, signal: AbortSignal) => Promise<T>) {
    if (lock.current || scope.signal.aborted) return;
    lock.current = true;
    const controller = new AbortController();
    active.current = controller;
    const signal = AbortSignal.any([scope.signal, controller.signal]);
    const request: Request = (path, decode, options) => scope.request(path, decode, { ...options, signal });
    setState({ busy: true });
    try {
      await scope.verify?.();
      signal.throwIfAborted();
      const result = await operation(request, signal);
      if (!signal.aborted) {
        setState({ busy: false, result });
        if (refresh && !scope.signal.aborted) client.invalidate();
      }
    } catch (error) {
      if (!signal.aborted) {
        setState({ busy: false, error: error instanceof Error ? error : new Error('Request unavailable.') });
        if (error instanceof ApiError && [403, 404].includes(error.status)) await scope.verify?.().catch(() => undefined);
      }
    } finally {
      lock.current = false;
    }
  }
  function clear() {
    active.current?.abort();
    setState({ busy: false });
  }
  return { ...state, run, clear };
}
