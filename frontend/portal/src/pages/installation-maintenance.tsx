import { useRef, useState } from 'react';
import { ApiError, record, version } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Refresh } from '../ui';
import type { deploymentSettings } from './configuration-plan';

const route = '/api/v1/platform/configuration/maintenance';
const fail = () => new ApiError(0,'The Build maintenance response could not be verified.');
type Running = Pick<ReturnType<typeof deploymentSettings>,'admissionEnabled'|'dispatchEnabled'|'publicationEnabled'>;
type Change = {version:1; operation:string; expectedEpoch:number; enabled:boolean};

function custody(input:unknown) {
  const s = record(input);
  if (typeof s.enabled !== 'boolean' || !version(s.epoch) || !version(s.activeLeases) || !version(s.unresolvedDispatches)) throw fail();
  return {enabled:s.enabled,epoch:s.epoch,activeLeases:s.activeLeases,unresolvedDispatches:s.unresolvedDispatches};
}
type State = ReturnType<typeof custody>;
export function maintenanceState(input:unknown) {
  const response = record(input);
  if (response.status !== 'Read') throw fail();
  return custody(response.state);
}
export function maintenanceReceipt(input:unknown, change:Pick<Change,'expectedEpoch'|'enabled'>) {
  const response = record(input), state = custody(response.state);
  const epoch = response.status === 'Applied' ? change.expectedEpoch + 1 : response.status === 'AlreadyApplied' ? change.expectedEpoch : null;
  if (state.epoch !== epoch || state.enabled !== change.enabled) throw fail();
  return state;
}

function MaintenanceActions({ state, running, refreshing }: { state:State; running:Running; refreshing:boolean }) {
  const intent = useRef<Change | null>(null);
  const tx = useAction<State>();
  const open = running.admissionEnabled || running.dispatchEnabled || running.publicationEnabled;
  const draining = !state.enabled && state.activeLeases > 0;
  function perform() {
    const enabled = !state.enabled, previous = intent.current;
    const body = previous && previous.expectedEpoch === state.epoch && previous.enabled === enabled ? previous :
      {version:1 as const,operation:crypto.randomUUID(),expectedEpoch:state.epoch,enabled};
    intent.current = body;
    void tx.run(request => request(route,value => maintenanceReceipt(value,body),{method:'POST',body}));
  }
  return <div className="stack">
    {open && <p>Close admission, dispatch and publication in the running Worker before changing maintenance.</p>}
    {draining && <p>Wait for the active leases to drain before beginning maintenance.</p>}
    <Confirm key={state.epoch} label={state.enabled ? 'End maintenance' : 'Begin maintenance'} disabled={tx.busy || refreshing || open || draining} action={perform}>
      {state.enabled ? <p>End maintenance at epoch {state.epoch}. Restart the Worker afterwards to adopt the new epoch.</p> :
        <p>Begin maintenance at epoch {state.epoch}. The new epoch stops an earlier Worker from acquiring Build work.</p>}
    </Confirm>
    <Feedback pending={tx.busy} error={tx.error}/>
    {tx.result && tx.result.epoch >= state.epoch && <p role="status">{tx.result.enabled ? 'Maintenance began' : 'Maintenance ended'} at epoch {tx.result.epoch}.
      {!tx.result.enabled && ' Restart the Worker to adopt it.'}</p>}
  </div>;
}

export function InstallationMaintenance({ running, grants }: { running:Running; grants:Set<string> }) {
  const [open,setOpen] = useState(false);
  const view = useRead(open ? route : null,maintenanceState);
  if (!open) return <button type="button" onClick={() => setOpen(true)}>View Build maintenance</button>;
  return <section><h3>Build maintenance</h3><Refresh query={view}>Refresh maintenance</Refresh>
    <Feedback error={view.error} pending={view.isPending}/>
    {!view.error && view.data && <><Facts data={view.data}/>
      {grants.has('installation.configuration.activate') && <MaintenanceActions state={view.data} running={running} refreshing={view.isFetching}/>}</>}
  </section>;
}
