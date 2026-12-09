import { useRef, useState } from 'react';
import { ApiError, digest, record, rows, sameId, type Row, uuid, version } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Panel, Table } from '../ui';

const route = '/api/v1/platform/provider-configuration';
export const providerConfigurationGrant = 'installation.providers.configure';
const invalid = () => new ApiError(0, 'Provider configuration could not be verified.');
const sha = (value: unknown): value is string => digest(value) && value === value.toLowerCase();
const label = (value: unknown): value is string => typeof value === 'string' && /^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/.test(value);
const providerRef = (value: unknown): value is string => typeof value === 'string' && /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(value);
const optionalLabel = (value: unknown): value is string | null => value === null || label(value);
const optionalTime = (value: unknown): value is string | null => value === null || typeof value === 'string' && Number.isFinite(Date.parse(value));
type Change = 'stage' | 'activate' | 'rollback';
const actions: Change[] = ['stage', 'activate', 'rollback'];
const selectionActions = new Set<string>(actions);
type Intent = { operation: string; expectedVersion: number; expectedInventory: string; sourceVersion: number; generation: string | null; proof?: string };
type ChangeRequest = { action: Change; body: Intent; expectedGeneration?: string };

function profile(value: Row) {
  const { generation, revision, profile, routing, hasEnrolledFallback, roles } = value;
  if (!uuid(generation) || !sha(revision) || !label(profile) || !label(routing) || typeof hasEnrolledFallback !== 'boolean' ||
      !Array.isArray(roles) || roles.length > 16 || !roles.every(label)) throw invalid();
  const providers = rows(value.providers).map(entry => {
    const { provider, model, modelRevision, enabled, funding, location, adapter, credentialMechanism, evidenceRevision,
      qualifiedAtUtc, statusExpiresAtUtc, inputTokens, outputTokens, qualification, executionMode, enrolledRoles } = entry;
    if (!(provider === null || providerRef(provider)) || !optionalLabel(model) || !optionalLabel(modelRevision) ||
        !optionalLabel(adapter) || !optionalLabel(credentialMechanism) ||
        typeof enabled !== 'boolean' || !label(funding) || !label(location) || !label(qualification) ||
        !(executionMode === null || executionMode === 'PureInference') || !Array.isArray(enrolledRoles) ||
        enrolledRoles.length > 16 || !enrolledRoles.every(label) ||
        !(evidenceRevision === null || sha(evidenceRevision)) ||
        !optionalTime(qualifiedAtUtc) || !optionalTime(statusExpiresAtUtc) ||
        !(inputTokens === null || version(inputTokens) && inputTokens > 0 && inputTokens <= 65_536) ||
        !(outputTokens === null || version(outputTokens) && outputTokens > 0 && outputTokens <= 8_192)) throw invalid();
    return { provider: provider ?? 'Withheld', model, modelRevision, enabled, funding, location, adapter, credentialMechanism, evidenceRevision,
      qualifiedAtUtc, statusExpiresAtUtc, inputTokens, outputTokens, qualification, executionMode, enrolledRoles };
  });
  if (providers.length > 32) throw invalid();
  return { generation, revision, profile, routing, roles, hasEnrolledFallback, providers };
}

function selection(value: unknown) {
  if (value === null) return null;
  const { version: selectedVersion, generation, inventory, action } = record(value);
  if (!version(selectedVersion) || selectedVersion === 0 || !uuid(generation) || !sha(inventory) ||
      typeof action !== 'string' || !selectionActions.has(action)) throw invalid();
  return { version: selectedVersion, generation, inventory, action };
}

export function providerConfiguration(raw: unknown) {
  const data = record(raw);
  if (data.version !== 1) throw invalid();
  if (data.owner === 'deployment' && data.inventory === null && data.expectedVersion === 0)
    return { owner: 'deployment' } as const;
  const { expectedVersion, loadedVersion, inventory, runningGeneration, defaultGeneration, rollbackTargets, dispatchEnabled, stoppedProviders } = data;
  const latest = selection(data.latest);
  const selected = selection(data.selected);
  const profiles = rows(data.generations).map(profile);
  const ids = new Set(profiles.map(item => item.generation));
  const rollback = rows(rollbackTargets).map(target => {
    if (!selected || !version(target.version) || target.version >= selected.version || !uuid(target.generation) ||
        !profiles.some(profile => sameId(profile.generation, target.generation) && profile.revision === target.revision)) throw invalid();
    return { version: target.version, generation: target.generation };
  });
  if (data.owner !== 'managed' || !version(expectedVersion) || !version(loadedVersion) || loadedVersion > (selected?.version ?? 0) ||
      !sha(inventory) || !uuid(runningGeneration) || !ids.has(runningGeneration) || !uuid(defaultGeneration) || !ids.has(defaultGeneration) ||
      profiles.length > 16 || profiles.length !== ids.size || expectedVersion !== (latest?.version ?? 0) ||
      selected && (!ids.has(selected.generation) || selected.action === 'stage' || selected.version > expectedVersion) ||
      rollback.length > 33 || new Set(rollback.map(target => target.version)).size !== rollback.length ||
      typeof dispatchEnabled !== 'boolean' || !Array.isArray(stoppedProviders) || stoppedProviders.length > 128 ||
      !stoppedProviders.every(providerRef)) throw invalid();
  return { owner: 'managed', expectedVersion, inventory, runningGeneration, defaultGeneration, loadedVersion, latest, selected,
    rollback, dispatchEnabled, stoppedProviders, profiles } as const;
}

type Managed = Extract<ReturnType<typeof providerConfiguration>, { owner: 'managed' }>;
type Profile = ReturnType<typeof profile>;

function plan(raw: unknown, state: Managed, target: Profile) {
  const value = record(raw);
  if (value.version !== 1 || value.expectedVersion !== state.expectedVersion || value.inventory !== state.inventory ||
      !sameId(value.generation, target.generation) || value.revision !== target.revision || value.restartRequired !== true || !sha(value.planDigest)) throw invalid();
  return { expectedVersion: state.expectedVersion, generation: target.generation, proof: value.planDigest };
}

function receipt(raw: unknown, state: Managed, request: ChangeRequest, actor: string) {
  const value = record(raw);
  const { action, body } = request;
  if (value.version !== body.expectedVersion + 1 || value.action !== action || !sameId(value.actor, actor) ||
      !sameId(value.operation, body.operation) || value.inventory !== body.expectedInventory || value.sourceVersion !== body.sourceVersion ||
      !state.profiles.some(target => sameId(target.generation, value.generation) && target.revision === value.revision) ||
      request.expectedGeneration && !sameId(value.generation, request.expectedGeneration) ||
      action === 'stage' && !sameId(value.generation, body.generation) ||
      action === 'rollback' && body.sourceVersion === 0 && !sameId(value.generation, state.defaultGeneration)) throw invalid();
  return { version: value.version, action };
}

function Profiles({ state, grants, actor }: { state: Managed; grants: Set<string>; actor: string }) {
  const [generation, setGeneration] = useState(state.runningGeneration);
  const [rollback, setRollback] = useState('');
  const rollbackTarget = state.rollback.find(target => String(target.version) === rollback);
  const last = useRef<ChangeRequest | null>(null);
  const preview = useAction<ReturnType<typeof plan>>(false);
  const effect = useAction<ReturnType<typeof receipt>>();
  const current = state.profiles.find(candidate => candidate.generation === generation);
  const staged = state.latest?.action === 'stage' && state.latest.inventory === state.inventory ? state.latest : null;
  const verifiedPlan = preview.result?.generation === generation && preview.result.expectedVersion === state.expectedVersion ? preview.result : undefined;
  const permits = (action: Change) => grants.has('installation.engineering.' + action);

  function send(request: ChangeRequest) {
    last.current = request;
    const { action, body } = request;
    const { proof, sourceVersion, ...parameters } = body;
    const input = action === 'stage' ? { version: 1, ...parameters, planDigest: proof ?? null } : { version: 1, ...parameters, sourceVersion };
    void effect.run(call => call(route + '/' + action, raw => receipt(raw, state, request, actor), { method: 'POST', body: input }));
  }

  function change(action: Change, sourceVersion: number, target: string | null, proof?: string, expectedGeneration?: string) {
    send({ action, expectedGeneration, body: { operation: crypto.randomUUID(), expectedVersion: state.expectedVersion,
      expectedInventory: state.inventory, sourceVersion, generation: target, proof } });
  }

  return <>
    <label>Enrolled provider configuration<select value={generation} disabled={effect.busy} onChange={event => {
      setGeneration(event.target.value);
      preview.clear();
    }}>
      {state.profiles.map(candidate => <option key={candidate.generation} value={candidate.generation}>{candidate.profile} · {candidate.generation}</option>)}
    </select></label>
    {current && <>
      <Facts data={{ catalogRevision: current.revision, routing: current.routing, enrolledFallback: current.hasEnrolledFallback, roles: current.roles }}/>
      <Table caption="Selected configuration providers and models" data={current.providers.map(row => ({ ...row,
        enabled: row.enabled && !state.stoppedProviders.includes(String(row.provider)) }))}
        columns={[{ key: 'provider' }, { key: 'model' }, { key: 'modelRevision' }, { key: 'enabled', title: 'Registered and individually enabled' },
          { key: 'qualification' }, { key: 'executionMode' }, { key: 'enrolledRoles' }, { key: 'adapter' }, { key: 'credentialMechanism' }, { key: 'funding' }, { key: 'location' },
          { key: 'inputTokens', title: 'Maximum input tokens' }, { key: 'outputTokens', title: 'Maximum output tokens' },
          { key: 'evidenceRevision' }, { key: 'qualifiedAtUtc' }, { key: 'statusExpiresAtUtc' }]}/>
      {permits('stage') && <button type="button" disabled={preview.busy || effect.busy} onClick={() => {
        void preview.run(call => call(route + '/plan', raw => plan(raw, state, current), { method: 'POST',
          body: { version: 1, expectedVersion: state.expectedVersion, expectedInventory: state.inventory, generation } }));
      }}>Validate provider configuration</button>}
      {verifiedPlan && permits('stage') && <Confirm label="Stage provider configuration" disabled={effect.busy}
        action={() => change('stage', 0, generation, verifiedPlan.proof)}>
        <p>Stage the exact enrolled catalog. This operation does not change the running registry.</p>
      </Confirm>}
    </>}
    {staged && permits('activate') && <Confirm label="Activate provider configuration" disabled={effect.busy}
      action={() => change('activate', staged.version, null, undefined, staged.generation)}>
      <p>Select staged version {staged.version} for the next Worker restart.</p>
    </Confirm>}
    {state.selected && permits('rollback') && <>
      <label>Provider rollback version<select value={rollback} onChange={event => setRollback(event.target.value)}>
        <option value="">Select a prior version</option>
        {state.rollback.map(target => <option key={target.version} value={target.version}>
          {target.version === 0 ? '0 · Deployment default' : `${target.version} · ${target.generation}`}</option>)}
      </select></label>
      <Confirm label="Roll back provider configuration" disabled={effect.busy || !rollbackTarget}
        action={() => { if (rollbackTarget) change('rollback', rollbackTarget.version, null, undefined, rollbackTarget.generation); }}>
        <p>Select version {rollback} for the next Worker restart.</p>
      </Confirm>
    </>}
    <Feedback pending={preview.busy || effect.busy} error={preview.error ?? effect.error}/>
    {effect.result && <p role="status">Recorded {effect.result.action} as version {effect.result.version}.</p>}
    {effect.error && last.current && permits(last.current.action) && <button type="button" disabled={effect.busy}
      onClick={() => { if (last.current) send(last.current); }}>Retry exact provider change</button>}
  </>;
}

export function ProviderConfiguration({ grants, actor }: { grants: Set<string>; actor: string }) {
  const view = useRead(route, providerConfiguration);
  const state = view.error ? undefined : view.data;
  return <Panel title="Provider and model configuration" actions={<button type="button" disabled={view.isFetching}
    onClick={() => void view.refetch()}>Refresh provider configuration</button>}>
    <Feedback pending={view.isPending} error={view.error}/>
    {state?.owner === 'deployment' && <p>The deployment owns provider and model configuration.</p>}
    {state?.owner === 'managed' && <>
      <Facts data={{ inventoryRevision: state.inventory, currentVersion: state.expectedVersion, loadedVersion: state.loadedVersion,
        runningGeneration: state.runningGeneration, dispatchEnabled: state.dispatchEnabled, selectedGeneration: state.selected?.generation ?? state.defaultGeneration }}/>
      {state.selected && state.selected.version !== state.loadedVersion && <p>The selected configuration awaits Worker restart.</p>}
      <Profiles key={state.inventory} state={state} grants={grants} actor={actor}/>
    </>}
  </Panel>;
}
