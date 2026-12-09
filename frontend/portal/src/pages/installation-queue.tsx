import { utcTimestamp, ApiError, record, version } from '../api';
import { useRead } from '../session';
import { Refresh, Facts, Feedback, MetricCards, Panel } from '../ui';

export { queueGrant } from './installation-grants';

export function queueObservation(value: unknown) {
  const observation = record(value);
  const { capacity, completedChecks, observedAtUtc, queuedChecks, ready } = observation;
  if (observation.version !== 1 || !version(capacity) || capacity < 1 || capacity > 4096 ||
      !version(queuedChecks) || !version(completedChecks) || queuedChecks + completedChecks > capacity ||
      typeof ready !== 'boolean' || !utcTimestamp(observedAtUtc)) {
    throw new ApiError(0, 'Queue observation could not be verified.');
  }
  return { capacity, completedChecks, observedAtUtc, queuedChecks, ready };
}

export function InstallationQueue() {
  const view = useRead('/api/v1/platform/queue', queueObservation);
  const page = view.error ? undefined : view.data;
  return <Panel title="Installation diagnostic queue" actions={<Refresh query={view}>Refresh queue observation</Refresh>}>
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
