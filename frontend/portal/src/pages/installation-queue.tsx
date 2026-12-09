import { ApiError, record, version } from '../api';
import { useRead } from '../session';
import { Facts, Feedback, MetricCards, Panel } from '../ui';

export const queueGrant = 'installation.queue.read';

export function queueObservation(value: unknown) {
  const observation = record(value);
  const { capacity, completedChecks, observedAtUtc, queuedChecks, ready } = observation;
  if (observation.version !== 1 || !version(capacity) || capacity < 1 || capacity > 4096 ||
      !version(queuedChecks) || !version(completedChecks) || queuedChecks + completedChecks > capacity ||
      typeof ready !== 'boolean' || typeof observedAtUtc !== 'string' ||
      !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|\+00:00)$/.test(observedAtUtc) ||
      !Number.isFinite(Date.parse(observedAtUtc))) {
    throw new ApiError(0, 'Queue observation could not be verified.');
  }
  return { capacity, completedChecks, observedAtUtc, queuedChecks, ready };
}

export function InstallationQueue() {
  const view = useRead('/api/v1/platform/queue', queueObservation);
  const page = view.error ? undefined : view.data;
  return <Panel title="Installation diagnostic queue" actions={<button type="button" disabled={view.isFetching}
    onClick={() => void view.refetch()}>Refresh queue observation</button>}>
    <p>Retained synthetic checks on this Worker. Completed checks count toward capacity.</p>
    <Feedback error={view.error} pending={view.isPending}/>
    {page && <>
      <Facts data={{ queueState: page.ready ? 'Ready' : 'Stopped', observedAt: page.observedAtUtc }}/>
      <MetricCards entries={[
        { name: 'Queued checks', value: page.queuedChecks },
        { name: 'Completed checks', value: page.completedChecks },
        { name: 'Queue capacity', value: page.capacity },
      ]}/>
    </>}
  </Panel>;
}
