import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, type Decoder, type Request, scopedRequest, workspacePath } from './api';

type Scope = { request: Request; generation: number; workspace: string; verify?: () => Promise<void>; signal: AbortSignal };
const DataContext = createContext<Scope | null>(null);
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
  return <DataContext.Provider value={scope}><QueryClientProvider client={client}>{children}</QueryClientProvider></DataContext.Provider>;
}
export function useScope() {
  const scope = useContext(DataContext);
  if (!scope) throw new Error('Missing authority scope');
  return scope;
}
export function useRead<T>(path: string | null, decode: Decoder<T>, options: { poll?: number; public?: boolean } = {}) {
  const scope = useScope();
  const client = useQueryClient();
  const refresh = options.poll;
  useEffect(() => {
    if (!refresh || path === null) return;
    const changed = () => {
      if (document.hidden) void client.cancelQueries({ queryKey: [scope.generation, path], exact: true });
    };
    document.addEventListener('visibilitychange', changed);
    return () => document.removeEventListener('visibilitychange', changed);
  }, [client, scope.generation, path, refresh]);
  return useQuery({
    queryKey: [scope.generation, path], enabled: path !== null,
    queryFn: async ({ signal }) => {
      try { return await scope.request(path!, decode, { signal, public: options.public }); }
      catch (error) {
        if (!signal.aborted && error instanceof ApiError && [403, 404].includes(error.status)) await scope.verify?.();
        throw error;
      }
    },
    refetchInterval: options.poll ? result => {
      const error = result.state.error;
      if (error instanceof ApiError && [401, 403, 404].includes(error.status)) return false;
      const minimum = Math.max(30_000, options.poll!);
      if (error instanceof ApiError && error.status === 429) return 300_000;
      return error ? Math.min(300_000, minimum * 4) : minimum;
    } : false,
    refetchIntervalInBackground: false,
  });
}
export const useWorkspace = () => workspacePath(useScope().workspace);
export function useAction<T>(refresh = true) {
  const scope = useScope();
  const client = useQueryClient();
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
