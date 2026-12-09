import { useRef, useState } from 'react';
import { ApiError, digest, record, rows, sameId, uuid, version } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Panel } from '../ui';

export { providerRegistrationRead, providerRegistrationManage } from './installation-grants';

const route = '/api/v1/platform/provider-registrations';
const labels = { register: 'Register', disable: 'Disable', 're-enable': 'Re-enable' } as const;
type Action = keyof typeof labels;
const invalid = () => new ApiError(0, 'Provider registration evidence could not be verified.');
const qualifiedId = (value: unknown): value is string =>
  typeof value === 'string' && /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(value);

export function registrationState(raw: unknown) {
  const value = record(raw);
  const { expectedVersion, loadedVersion, inventory, selectedGeneration, runningGeneration } = value;
  if (value.version !== 1 || !version(expectedVersion) || !version(loadedVersion) || loadedVersion > expectedVersion ||
      !digest(inventory) || inventory !== inventory.toLowerCase() || !uuid(selectedGeneration) || !uuid(runningGeneration))
    throw invalid();
  const choices = rows(value.choices).map(row => {
    const { provider, action, generation, model, revision } = row;
    if (!qualifiedId(provider) || typeof action !== 'string' || !Object.hasOwn(labels, action) ||
        !uuid(generation) || sameId(generation, selectedGeneration) ||
        !(model === null || typeof model === 'string' && /^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/.test(model)) ||
        !digest(revision) || revision !== revision.toLowerCase()) throw invalid();
    return { provider, action: action as Action, generation, model, revision };
  });
  if (choices.length > 15 || new Set(choices.map(choice => choice.generation.toLowerCase())).size !== choices.length)
    throw invalid();
  return { expectedVersion, loadedVersion, inventory, selectedGeneration, runningGeneration, choices };
}

type State = ReturnType<typeof registrationState>;
type Choice = State['choices'][number];
type Intent = { operation: string; expectedVersion: number; expectedInventory: string; expectedBase: string;
  provider: string; action: Action; target: string; declaration: string | null; sourceVersion: number | null };
type Change = { effect: 'declare' | 'activate'; body: Intent; choice: Choice };

export function registrationReceipt(raw: unknown, request: Change, actor: string) {
  const value = record(raw);
  const { effect, body, choice } = request;
  if (value.version !== 1 || !sameId(value.operation, body.operation) || !sameId(value.actor, actor) ||
      !sameId(value.generation, body.target) || !sameId(value.expectedBase, body.expectedBase) || value.action !== body.action ||
      value.provider !== body.provider || value.effect !== effect || value.generationVersion !== body.expectedVersion + 1 ||
      value.inventory !== body.expectedInventory || value.revision !== choice.revision ||
      value.sourceVersion !== body.sourceVersion || (body.declaration === null ? value.declaration !== null :
        !sameId(value.declaration, body.declaration)) || value.restartRequired !== (effect === 'activate')) throw invalid();
  return { effect, version: body.expectedVersion + 1, request };
}

function RegistrationActions({ state, actor }: { state: State; actor: string }) {
  const [target, setTarget] = useState('');
  const choice = state.choices.find(item => item.generation === target);
  const previous = useRef<Change | null>(null);
  const effect = useAction<ReturnType<typeof registrationReceipt>>();
  const staged = effect.result?.effect === 'declare' ? effect.result : undefined;
  const canActivate = staged && choice && staged.request.body.expectedBase === state.selectedGeneration &&
    staged.request.body.expectedInventory === state.inventory && choice.generation === staged.request.body.target &&
    staged.version <= state.expectedVersion;

  function submit(change: Change) {
    previous.current = change;
    void effect.run(call => call(route + '/' + change.effect, raw => registrationReceipt(raw, change, actor),
      { method: 'POST', body: { version: 1, ...change.body } }));
  }

  function change(action: Change['effect']) {
    if (!choice || action === 'activate' && !canActivate) return;
    submit({ effect: action, choice, body: { operation: crypto.randomUUID(), expectedVersion: state.expectedVersion,
      expectedInventory: state.inventory, expectedBase: state.selectedGeneration, provider: choice.provider,
      action: choice.action, target: choice.generation, declaration: action === 'activate' ? staged!.request.body.operation : null,
      sourceVersion: action === 'activate' ? staged!.version : null } });
  }

  return <>
    <label>Approved provider transition<select value={target} disabled={effect.busy} onChange={event => setTarget(event.target.value)}>
      <option value="">Select a provider transition</option>
      {state.choices.map(option => <option key={option.generation} value={option.generation}>
        {labels[option.action]} {option.provider}{option.model ? ` · ${option.model}` : ''}
      </option>)}
    </select></label>
    {choice && <Confirm label="Declare provider transition" disabled={effect.busy} action={() => change('declare')}>
      <p>{labels[choice.action]} {choice.provider} using the approved configuration. The running registry remains active.</p>
    </Confirm>}
    {canActivate && <Confirm label="Activate provider transition" disabled={effect.busy} action={() => change('activate')}>
      <p>Apply declared version {staged.version} at the next Worker restart.</p>
    </Confirm>}
    <Feedback pending={effect.busy} error={effect.error}/>
    {effect.result && <p role="status">Recorded provider {effect.result.effect} at version {effect.result.version}.</p>}
    {effect.error && previous.current && <button type="button" disabled={effect.busy}
      onClick={() => { if (previous.current) submit(previous.current); }}>Retry exact provider registration change</button>}
  </>;
}

export function ProviderRegistration({ manage, actor }: { manage: boolean; actor: string }) {
  const view = useRead(route, registrationState);
  const state = view.error ? undefined : view.data;
  return <Panel title="Provider registrations" actions={<button type="button" disabled={view.isFetching}
    onClick={() => void view.refetch()}>Refresh provider registrations</button>}>
    <Feedback pending={view.isPending} error={view.error}/>
    {state && <>
      <Facts data={{ runningGeneration: state.runningGeneration, loadedVersion: state.loadedVersion,
        selectedGeneration: state.selectedGeneration, catalogVersion: state.expectedVersion }}/>
      {state.selectedGeneration !== state.runningGeneration && <p>The selected provider configuration awaits Worker restart.</p>}
      {state.choices.length === 0 ? <p>No approved provider transitions are available for this configuration.</p> :
        manage && <RegistrationActions state={state} actor={actor}/>}
    </>}
  </Panel>;
}
