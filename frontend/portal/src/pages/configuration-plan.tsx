import { useState } from 'react';
import { ApiError, digest, record } from '../api';
import { useAction } from '../session';
import { Feedback } from '../ui';

const invalid = () => new ApiError(0, 'The configuration response could not be verified.');
export function stopProviderRef(value: unknown): value is string {
  return typeof value === 'string' && value.length > 0 && value.length <= 128 &&
    !/[^A-Za-z0-9._:/-]/.test(value) && (!/[:/]/.test(value) || /^[A-Za-z0-9]/.test(value));
}
export function deploymentSettings(value: unknown) {
  const config = record(value);
  if (config.owner !== 'deployment' || !digest(config.revision) || config.restartRequired !== true ||
      typeof config.admissionEnabled !== 'boolean' || typeof config.dispatchEnabled !== 'boolean' ||
      typeof config.publicationEnabled !== 'boolean' || !Array.isArray(config.disabledProviders) ||
      !config.disabledProviders.every(stopProviderRef)) throw invalid();
  return {owner:config.owner, revision:config.revision, admissionEnabled:config.admissionEnabled,
    dispatchEnabled:config.dispatchEnabled, publicationEnabled:config.publicationEnabled,
    disabledProviders:config.disabledProviders, restartRequired:config.restartRequired};
}

type Policy = ReturnType<typeof deploymentSettings>;
const fields = ['admissionEnabled','dispatchEnabled','publicationEnabled','disabledProviders'] as const;
type Field = typeof fields[number];
type Proposed = Pick<Policy,Field>;

export function providersInput(raw: string): string[] | null {
  if (!raw.trim()) return [];
  const names = raw.split(',').map(value => value.trim());
  if (names.length > 128 || names.join(',').length > 4096 || !names.every(stopProviderRef) ||
    new Set(names).size !== names.length) return null;
  return names;
}
function matches(key:Field, left:Proposed, right:Proposed) {
  if (key !== 'disabledProviders') return left[key] === right[key];
  const a = [...left.disabledProviders].sort(), b = [...right.disabledProviders].sort();
  return a.length === b.length && a.every((value,i) => value === b[i]);
}
export function decodePlan(value:unknown, baseline:Policy, submitted:Proposed) {
  const plan = record(value);
  const current = deploymentSettings(plan.current), proposed = deploymentSettings(plan.proposed);
  const changed = fields.filter(key => !matches(key,current,proposed));
  if (plan.version !== 1 || plan.owner !== 'deployment' || current.revision !== baseline.revision ||
      fields.some(key => !matches(key,current,baseline) || !matches(key,proposed,submitted)) ||
      !Array.isArray(plan.changedFields) || plan.changedFields.length !== changed.length ||
      !changed.every(key => (plan.changedFields as unknown[]).includes(key)) ||
      plan.requiresRestart !== (changed.length > 0) || (current.revision === proposed.revision) !== (changed.length === 0)) throw invalid();
  return {current,proposed,changed,requiresRestart:changed.length > 0};
}

const labels = {admissionEnabled:'Admission',dispatchEnabled:'Dispatch',publicationEnabled:'Publication',disabledProviders:'Disabled providers'};
export function ConfigurationPlan({ current }: { current:Policy }) {
  const [toggles,setToggles] = useState({admissionEnabled:current.admissionEnabled,dispatchEnabled:current.dispatchEnabled,publicationEnabled:current.publicationEnabled});
  const [raw,setRaw] = useState(current.disabledProviders.join(', '));
  const preview = useAction<ReturnType<typeof decodePlan>>(false);
  const disabled = providersInput(raw);
  return <form className="stack narrow" aria-label="Preview startup configuration" onSubmit={event => {
    event.preventDefault();
    if (!disabled) return;
    const proposed = {...toggles,disabledProviders:disabled};
    void preview.run(request => request('/api/v1/platform/configuration/plan',value => decodePlan(value,current,proposed),
      {method:'POST',body:{version:1,expectedRevision:current.revision,proposed}}));
  }}>
    <h3>Preview startup configuration</h3>
    <fieldset disabled={preview.busy}><legend>Proposed settings</legend>
      {(['admissionEnabled','dispatchEnabled','publicationEnabled'] as const).map(key => <label key={key}>
        <input type="checkbox" checked={toggles[key]} onChange={event => {
          preview.clear(); setToggles({...toggles,[key]:event.target.checked});
        }}/>{labels[key]}</label>)}
      <label>Disabled provider IDs (comma-separated)<input value={raw} maxLength={4352} onChange={event => {preview.clear();setRaw(event.target.value);}}/></label>
    </fieldset>
    {!disabled && <p role="alert">Enter distinct provider IDs using letters, digits, dots, hyphens or underscores.</p>}
    <button type="submit" disabled={preview.busy || !disabled}>Preview changes</button>
    <Feedback pending={preview.busy} error={preview.error}/>
    {preview.result && <div role="status">
      {preview.result.changed.length ? <><p>Changes requiring restart</p><ul>{preview.result.changed.map(key => <li key={key}>{labels[key]}</li>)}</ul></> :
        <p>No configuration changes.</p>}
      <p>Proposed revision <code>{preview.result.proposed.revision}</code></p>
    </div>}
  </form>;
}
