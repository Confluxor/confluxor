import { accessDenied, ApiError } from './api';

type Reader<T> = (signal: AbortSignal) => Promise<T>;
type Snapshot<T> = { data?: T; error: Error | null; isPending: boolean; isFetching: boolean; isFetchedAfterMount: boolean };
const pending = { error: null, isPending: true, isFetching: false, isFetchedAfterMount: false };

export class ScopedReads {
  readonly active = new Set<ScopedReadControl>();
  constructor(readonly signal: AbortSignal) {}
  invalidate() {
    const active = [...this.active];
    for (const read of active) read.cancel();
    for (const read of active) read.restart();
  }
  online = () => { for (const read of this.active) read.online(); };
  visibility = () => { for (const read of this.active) read.visibility(); };
  clear = () => { for (const read of this.active) read.clear(); };
}

type ScopedReadControl = { clear(): void; cancel(): void; restart(): void; visibility(): void; online(): void };

export class ScopedRead<T> {
  private state: Snapshot<T> = pending;
  private notify?: () => void;
  private controller?: AbortController;
  private timer?: ReturnType<typeof setTimeout>;
  private flight?: Promise<boolean>;
  private poll?: number;
  private paused = false;

  constructor(private readonly scope: ScopedReads, private readonly read: Reader<T> | null) {}

  snapshot = (): Snapshot<T> => this.scope.signal.aborted ? pending : this.state;

  subscribe = (notify: () => void) => {
    if (!this.read || this.scope.signal.aborted) return () => undefined;
    this.notify = notify;
    this.scope.active.add(this);
    void this.fetch();
    return () => {
      this.notify = undefined;
      this.scope.active.delete(this);
      this.clear();
    };
  };

  setPoll(poll?: number) {
    if (this.poll === poll) return;
    this.poll = poll;
    this.schedule();
  }

  visibility() {
    if (!this.poll) return;
    if (document.hidden) this.cancel();
    else this.schedule();
  }

  clear() {
    this.cancel();
    this.update(pending);
  }

  restart() { void this.fetch(); }

  online() {
    if (this.paused) void this.fetch();
    else this.schedule();
  }

  refetch = async ({ throwOnError = false } = {}) => {
    if (this.state.isFetchedAfterMount || !this.flight) this.cancel();
    if (!await this.fetch() && throwOnError)
      throw this.state.error ?? new ApiError(0, 'Current recorded evidence is unavailable.');
  };

  private update(next: Snapshot<T>) {
    this.state = next;
    this.notify?.();
  }

  private stopPolling() {
    if (this.timer !== undefined) clearTimeout(this.timer);
    this.timer = undefined;
  }

  private schedule() {
    this.stopPolling();
    if (!this.poll || this.controller || !this.notify || this.scope.signal.aborted ||
        document.hidden || !navigator.onLine || accessDenied(this.state.error)) return;
    const interval = Math.max(30_000, this.poll);
    const error = this.state.error;
    const delay = error instanceof ApiError && error.status === 429 ? 300_000 :
      error ? Math.min(300_000, 4 * interval) : interval;
    this.timer = setTimeout(() => { if (!document.hidden) void this.fetch(); }, delay);
  }

  cancel() {
    this.paused = false;
    this.stopPolling();
    this.controller?.abort();
    this.controller = undefined;
    this.flight = undefined;
    if (this.state.isFetching) this.update({ ...this.state, isFetching: false });
  }

  private async fetch() {
    if (!this.read || !this.notify || this.scope.signal.aborted) return false;
    if (this.flight) return this.flight;
    if (!navigator.onLine) {
      this.paused = true;
      return false;
    }
    this.paused = false;
    this.stopPolling();
    const owner = new AbortController();
    this.controller = owner;
    this.update({ ...this.state, isFetching: true });
    this.flight = this.finish(this.read, owner);
    return this.flight;
  }

  private async finish(read: Reader<T>, owner: AbortController) {
    try {
      const data = await read(owner.signal);
      if (this.controller !== owner || this.scope.signal.aborted) return false;
      this.update({ data, error: null, isPending: false, isFetching: false, isFetchedAfterMount: true });
      return true;
    } catch (failure) {
      if (this.controller !== owner || this.scope.signal.aborted) return false;
      const error = failure instanceof Error ? failure : new Error('Request unavailable.');
      this.update({ data: accessDenied(error) ? undefined : this.state.data, error,
        isPending: false, isFetching: false, isFetchedAfterMount: true });
      return false;
    } finally {
      if (this.controller === owner) {
        this.controller = undefined;
        this.flight = undefined;
        this.schedule();
      }
    }
  }
}
