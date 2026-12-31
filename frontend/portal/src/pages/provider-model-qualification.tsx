import { ApiError, record, utcTimestamp } from '../api';
import { useAction } from '../session';
import { Facts, Feedback } from '../ui';

const identifier = /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/;
const requirements = new Map<unknown, string>([
  ['independent-review', 'Independent review'],
  ['signed-route', 'Signed route'],
  ['personal-installed-subscription-catalogue-v1', 'Installed personal subscription catalogue'],
]);
const invalid = () => new ApiError(0, 'Provider model qualification could not be verified.');

export function modelQualification(raw: unknown, provider: string, model: string) {
  const { version, provider: subject, model: selected, modelRevision, requirement, status, observedAtUtc, routeStatusExpiresAtUtc } = record(raw);
  if (version !== 1 || subject !== provider || selected !== model || !identifier.test(provider) || !identifier.test(model) ||
    (modelRevision !== null && (typeof modelRevision !== 'string' || !identifier.test(modelRevision))) ||
    !requirements.has(requirement) ||
    (status !== 'current' && status !== 'unavailable') || !utcTimestamp(observedAtUtc) || !utcTimestamp(routeStatusExpiresAtUtc) ||
    (status === 'current' && (Date.parse(observedAtUtc) >= Date.parse(routeStatusExpiresAtUtc) ||
      requirement === 'independent-review' && modelRevision === null))) throw invalid();
  return { provider, model, modelRevision, requirement, status, observedAtUtc, routeStatusExpiresAtUtc };
}

export function ProviderModelQualification({ provider, model }: { provider: string; model: string }) {
  const action = useAction<ReturnType<typeof modelQualification>>(false);
  if (!identifier.test(provider) || !identifier.test(model)) return null;
  function check() {
    void action.run(request => request('/api/v1/platform/providers/model-qualification?provider=' + encodeURIComponent(provider),
      raw => modelQualification(raw, provider, model)));
  }
  const result = action.result;
  return <section aria-label={'Model qualification for ' + provider}>
    <button type="button" disabled={action.busy} onClick={check}>Check model qualification for {provider}</button>
    <Feedback error={action.error} pending={action.busy}/>
    {result && <Facts data={{
      'Model': result.model,
      'Model revision': result.modelRevision,
      'Required qualification': requirements.get(result.requirement) ?? null,
      'Qualification when checked': result.status === 'current' ? 'Current' : 'No current qualification',
      'Checked at': result.observedAtUtc,
      'Route status expires at': result.routeStatusExpiresAtUtc
    }}/>}
  </section>;
}
