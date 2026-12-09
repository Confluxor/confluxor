import { useState } from 'react';
import { ApiError, digest, record, rows, sameId, uuid, version } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Panel } from '../ui';
import { generationEvent } from './engineering-generations';

const route = '/api/v1/configuration/installation/telemetry/operations';
const invalid = () => new ApiError(0, 'Telemetry profile could not be verified.');

function sampling(raw: unknown) {
  const { sampleSeconds, traceSamplePercent, retentionDays, exportConfigured } = record(raw);
  if (!version(sampleSeconds) || sampleSeconds < 1 || sampleSeconds > 3600 ||
      !version(traceSamplePercent) || traceSamplePercent > 100 ||
      !version(retentionDays) || retentionDays < 1 || retentionDays > 365 ||
      typeof exportConfigured !== 'boolean') throw invalid();
  return { sampleSeconds, traceSamplePercent, retentionDays, exportConfigured };
}

export function telemetryProfileView(raw: unknown, actor: string) {
  const page = record(raw);
  if (page.schemaVersion !== 1) throw invalid();
  const running = page.running === null ? null : sampling(page.running);
  if (page.owner === 'deployment' && page.inventory === null) return { owner: page.owner, running } as const;
  const { inventory, loadedVersion, runningGeneration, selectedGeneration } = page;
  const head = page.version;
  if (page.owner !== 'managed' || !digest(inventory) || !version(head) || !version(loadedVersion) || head < loadedVersion ||
      !uuid(runningGeneration) || !uuid(selectedGeneration) || running === null) throw invalid();
  const profiles = rows(page.profiles).map(profile => {
    if (!uuid(profile.generation) || !digest(profile.revision)) throw invalid();
    return { generation: profile.generation, revision: profile.revision, sampling: sampling(profile.sampling) };
  });
  const approved = (id: unknown) => profiles.find(profile => sameId(profile.generation, id));
  const loaded = approved(runningGeneration);
  if (profiles.length > 16 || new Set(profiles.map(profile => profile.generation.toLowerCase())).size !== profiles.length ||
      !loaded || !approved(selectedGeneration) || loaded.sampling.sampleSeconds !== running.sampleSeconds ||
      loaded.sampling.traceSamplePercent !== running.traceSamplePercent ||
      profiles.some(profile => profile.sampling.retentionDays !== running.retentionDays ||
        profile.sampling.exportConfigured !== running.exportConfigured)) throw invalid();
  const stage = page.stage === null ? null : generationEvent(page.stage);
  if (stage && (stage.action !== 'stage' || stage.version !== head || stage.inventory !== inventory ||
      !sameId(stage.actor, actor) || approved(stage.generation)?.revision !== stage.revision)) throw invalid();
  const rollbacks = rows(page.rollbacks).map(item => {
    const profile = approved(item.generation);
    if (!version(item.version) || item.version >= head || !profile || sameId(profile.generation, selectedGeneration)) throw invalid();
    return { version: item.version, profile };
  });
  if (rollbacks.length > 33 || new Set(rollbacks.map(item => item.version)).size !== rollbacks.length) throw invalid();
  return { owner: page.owner, running, inventory, head, loadedVersion, runningGeneration, selectedGeneration,
    profiles, stage, rollbacks } as const;
}

type Managed = Extract<ReturnType<typeof telemetryProfileView>, { owner: 'managed' }>;

function ProfileActions({ state, actor }: { state: Managed; actor: string }) {
  const [choice, setChoice] = useState('');
  const [rollback, setRollback] = useState('');
  const result = useAction<ReturnType<typeof generationEvent>>();
  const profile = state.profiles.find(item => sameId(item.generation, choice));
  const staged = state.profiles.find(item => sameId(item.generation, state.stage?.generation));
  const prior = state.rollbacks.find(item => String(item.version) === rollback);

  function submit(action: 'stage' | 'activate' | 'rollback', selected: Managed['profiles'][number], sourceVersion: number) {
    const body = { version: 1, operation: crypto.randomUUID(), expectedVersion: state.head, expectedInventory: state.inventory,
      sourceVersion, generation: action === 'stage' ? selected.generation : null };
    void result.run(call => call(route + '/' + action, raw => {
      const receipt = generationEvent(raw);
      if (receipt.action !== action || receipt.version !== body.expectedVersion + 1 || receipt.inventory !== body.expectedInventory ||
          !sameId(receipt.actor, actor) || !sameId(receipt.operation, body.operation) || receipt.sourceVersion !== sourceVersion ||
          !sameId(receipt.generation, selected.generation) || receipt.revision !== selected.revision) throw invalid();
      return receipt;
    }, { method: 'POST', body }));
  }

  return <div className="stack">
    <label>Approved telemetry profile<select value={choice} onChange={event => setChoice(event.target.value)}>
      <option value="">Select a profile</option>
      {state.profiles.filter(item => !sameId(item.generation, state.selectedGeneration)).map(item =>
        <option key={item.generation} value={item.generation}>{item.sampling.sampleSeconds}s · {item.sampling.traceSamplePercent}% traces · {item.generation}</option>)}
    </select></label>
    {profile && <Confirm label="Stage telemetry profile" disabled={result.busy} action={() => submit('stage', profile, 0)}>
      <Facts data={profile.sampling}/>
    </Confirm>}
    {state.stage && staged && <Confirm label="Activate telemetry profile" disabled={result.busy}
      action={() => submit('activate', staged, state.stage!.version)}>
      <Facts data={staged.sampling}/>
    </Confirm>}
    {state.rollbacks.length > 0 && <label>Prior telemetry profile<select value={rollback} onChange={event => setRollback(event.target.value)}>
      <option value="">Select a prior version</option>
      {state.rollbacks.map(item => <option key={item.version} value={item.version}>{item.version} · {item.profile.generation}</option>)}
    </select></label>}
    {prior && <Confirm label="Roll back telemetry profile" disabled={result.busy} action={() => submit('rollback', prior.profile, prior.version)}>
      <Facts data={prior.profile.sampling}/>
    </Confirm>}
    <Feedback pending={result.busy} error={result.error}/>
  </div>;
}

export function InstallationTelemetryProfiles({ manage, actor }: { manage: boolean; actor: string }) {
  const view = useRead(route, raw => telemetryProfileView(raw, actor));
  const state = view.error ? undefined : view.data;
  return <Panel title="Telemetry sampling">
    <Feedback pending={view.isPending} error={view.error}/>
    {state?.running && <Facts data={state.running}/>}
    {state?.owner === 'deployment' && <p>The deployment owns this profile.</p>}
    {state?.owner === 'managed' && <>
      {!sameId(state.runningGeneration, state.selectedGeneration) && <p>The selected profile awaits Worker restart.</p>}
      {manage && <ProfileActions key={state.head} state={state} actor={actor}/>}
    </>}
  </Panel>;
}
