import { createContext, useCallback, useContext, useEffect, useRef, useState, useSyncExternalStore, type ReactNode } from 'react';
import { QueryClient, QueryObserver, notifyManager, type QueryObserverOptions } from '@tanstack/query-core';
import { accessDenied, ApiError, type Decoder, type Request, scopedRequest, workspacePath } from './api';

type Scope = { request: Request; generation: number; workspace: string; verify?: () => Promise<void>; signal: AbortSignal };
const DataContext = createContext<{ scope: Scope; client: QueryClient } | null>(null);
let generation = 0;
export function createScope(secret: string, workspace: string, rejected: () => void, lifetime: AbortSignal) {
  const controller = new AbortController();
  const signal = AbortSignal.any([controller.signal, lifetime]);
  const scope: Scope = { request: scopedRequest(secret, signal, rejected), workspace, generation: ++generation, signal };
  return { scope, dispose: () => controller.abort() };
}

export function DataScope({ scope, children }: { scope: Scope; children: ReactNode }) {
  const [client] = useState(() => new QueryClient({ defaultOptions: { queries: {
    staleTime: 20_000, gcTime: 0, retry: false, refetchOnReconnect: false, refetchOnWindowFocus: false,
  } } }));
  useEffect(() => {
    const clear = () => { void client.cancelQueries(); client.clear(); };
    scope.signal.addEventListener('abort', clear, { once: true });
    return () => { scope.signal.removeEventListener('abort', clear); clear(); };
  }, [client, scope]);
  useEffect(() => {
    client.mount();
    return () => client.unmount();
  }, [client]);
  return <DataContext.Provider value={{ scope, client }}>{children}</DataContext.Provider>;
}
function useScopedData() {
  const data = useContext(DataContext);
  if (!data) throw new Error('Missing authority scope');
  return data;
}
export const useScope = () => useScopedData().scope;
export function useRead<T>(path: string | null, decode: Decoder<T>,
  options: { poll?: number; public?: boolean; refetchOnMount?: 'always' } = {}) {
  const { scope, client } = useScopedData();
  const refresh = options.poll;
  useEffect(() => {
    if (!refresh || path === null) return;
    const changed = () => {
      if (document.hidden) void client.cancelQueries({ queryKey: [scope.generation, path], exact: true });
    };
    document.addEventListener('visibilitychange', changed);
    return () => document.removeEventListener('visibilitychange', changed);
  }, [client, scope.generation, path, refresh]);
  const settings: QueryObserverOptions<T> = {
    queryKey: [scope.generation, path], enabled: path !== null,
    ...(options.refetchOnMount === undefined ? {} : { refetchOnMount: options.refetchOnMount }),
    queryFn: async ({ signal }) => {
      try { return await scope.request(path!, decode, { signal, public: options.public }); }
      catch (error) {
        if (!signal.aborted && error instanceof ApiError && [403, 404].includes(error.status)) await scope.verify?.();
        throw error;
      }
    },
    refetchInterval: options.poll ? result => {
      const error = result.state.error;
      if (accessDenied(error)) return false;
      const minimum = Math.max(30_000, options.poll!);
      if (error instanceof ApiError && error.status === 429) return 300_000;
      return error ? Math.min(300_000, minimum * 4) : minimum;
    } : false,
    refetchIntervalInBackground: false,
  };
  // These reads render status in place and do not use a Suspense or hydration query boundary.
  const defaults = client.defaultQueryOptions(settings);
  const [observer] = useState(() => new QueryObserver(client, defaults));
  const result = observer.getOptimisticResult(defaults);
  useEffect(() => observer.setOptions(defaults), [defaults, observer]);
  useSyncExternalStore(useCallback(changed => {
    const unsubscribe = observer.subscribe(notifyManager.batchCalls(changed));
    observer.updateResult();
    return unsubscribe;
  }, [observer]), () => observer.getCurrentResult());
  return observer.trackResult(result);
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
        if (refresh) {
          const affected = { queryKey: [scope.generation] };
          // An initial fetch can still carry the pre-mutation snapshot.
          await client.cancelQueries(affected);
          if (!scope.signal.aborted) void client.invalidateQueries(affected);
        }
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
