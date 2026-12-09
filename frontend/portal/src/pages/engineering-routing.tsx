import { useState } from 'react';
import { ApiError, digest, record, rows, sameId, uuid, version } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Panel, Table } from '../ui';

const route = '/api/v1/configuration/installation/routing/engineering';
const invalid = () => new ApiError(0, 'Routing configuration could not be verified.');
const identifier = (value: unknown): value is string =>
  typeof value === 'string' && /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(value);

function option(raw: unknown) {
  const item = record(raw);
  if (!uuid(item.generation) || !digest(item.revision)) throw invalid();
  const bindings = rows(item.roleBindings).map(row => {
    if (!identifier(row.role) || !identifier(row.provider) || !(row.model === null || identifier(row.model))) throw invalid();
    return { role: row.role, provider: row.provider, model: row.model };
  });
  const order = item.routeOrder === null ? null : record(item.routeOrder);
  if (bindings.length > 128 || order && (!identifier(order.priority) ||
    !(order.preferredProvider === null || identifier(order.preferredProvider)))) throw invalid();
  return { generation: item.generation, revision: item.revision, bindings, order };
}

export function routingView(raw: unknown) {
  const page = record(raw);
  const { expectedVersion, loadedVersion, inventory, selectedGeneration, runningGeneration } = page;
  if (page.version !== 1 || page.profile !== 'engineering' || !version(expectedVersion) || !version(loadedVersion) ||
      loadedVersion > expectedVersion || !digest(inventory) || !uuid(selectedGeneration) || !uuid(runningGeneration)) throw invalid();
  const running = option({ generation: runningGeneration, revision: page.runningRevision,
    roleBindings: page.roleBindings, routeOrder: page.routeOrder });
  const choices = rows(page.choices).map(option);
  if (choices.length > 15 ||
      new Set(choices.map(item => item.generation.toLowerCase())).size !== choices.length ||
      choices.some(item => sameId(item.generation, selectedGeneration))) throw invalid();
  return { expectedVersion, loadedVersion, inventory, selectedGeneration, running, choices };
}

type Routing = ReturnType<typeof routingView>;
type Choice = Routing['choices'][number];

function RoutingActions({ state, actor }: { state: Routing; actor: string }) {
  const [target, setTarget] = useState('');
  const choice = state.choices.find(item => item.generation === target);
  const effect = useAction<{ operation: string; version: number; effect: 'declare' | 'activate'; target: string; base: string }>();
  const declaration = effect.result?.effect === 'declare' && effect.result.target === target &&
    effect.result.base === state.selectedGeneration && effect.result.version <= state.expectedVersion ? effect.result : undefined;

  function submit(kind: 'declare' | 'activate', selected: Choice) {
    const body = { version: 1, operation: crypto.randomUUID(), expectedVersion: state.expectedVersion, expectedInventory: state.inventory,
      expectedBase: state.selectedGeneration, target: selected.generation, declaration: kind === 'activate' ? declaration!.operation : null,
      sourceVersion: kind === 'activate' ? declaration!.version : null };
    void effect.run(call => call(route + '/' + kind, raw => {
      const receipt = record(raw);
      if (receipt.version !== 1 || receipt.effect !== kind || !sameId(receipt.actor, actor) || !sameId(receipt.operation, body.operation) ||
          !sameId(receipt.generation, body.target) || !sameId(receipt.expectedBase, body.expectedBase) ||
          receipt.inventory !== body.expectedInventory || receipt.revision !== selected.revision ||
          receipt.generationVersion !== body.expectedVersion + 1 || receipt.sourceVersion !== body.sourceVersion ||
          (body.declaration === null ? receipt.declaration !== null : !sameId(receipt.declaration, body.declaration)) ||
          receipt.restartRequired !== (kind === 'activate')) throw invalid();
      return { operation: body.operation, version: body.expectedVersion + 1, effect: kind, target: body.target, base: body.expectedBase };
    }, { method: 'POST', body }));
  }

  return <>
    <label>Approved routing variant<select value={target} onChange={event => setTarget(event.target.value)} disabled={effect.busy}>
      <option value="">Select a routing variant</option>
      {state.choices.map(item => <option key={item.generation} value={item.generation}>{String(item.order?.priority ?? 'Explicit routes')} · {item.generation}</option>)}
    </select></label>
    {choice && <>
      <Table caption="Proposed role bindings" data={choice.bindings} columns={[{key:'role'},{key:'provider'},{key:'model'}]}/>
      <Confirm label="Declare routing variant" action={() => submit('declare', choice)} disabled={effect.busy}>
        <p>Record consent for this exact routing variant.</p>
      </Confirm>
      {declaration && <Confirm label="Activate routing variant" action={() => submit('activate', choice)} disabled={effect.busy}>
        <p>Apply the declared variant when the Worker restarts.</p>
      </Confirm>}
    </>}
    {effect.result && <p role="status">Routing version {effect.result.version} recorded.</p>}
    <Feedback pending={effect.busy} error={effect.error}/>
  </>;
}

export function EngineeringRouting({ manage, actor }: { manage: boolean; actor: string }) {
  const view = useRead(route, routingView);
  const state = view.error ? undefined : view.data;
  return <Panel title="Engineering routing" actions={<button type="button" disabled={view.isFetching}
    onClick={() => void view.refetch()}>Refresh routing</button>}>
    <Feedback pending={view.isPending} error={view.error}/>
    {state && <>
      <Facts data={{ priority: String(state.running.order?.priority ?? 'Explicit routes'),
        preferredProvider: state.running.order?.preferredProvider ?? null, loadedVersion: state.loadedVersion }}/>
      <Table caption="Running role bindings" data={state.running.bindings} columns={[{key:'role'},{key:'provider'},{key:'model'}]}/>
      {state.running.generation !== state.selectedGeneration && <p>The selected routing variant awaits Worker restart.</p>}
      {manage && <RoutingActions state={state} actor={actor}/>}
    </>}
  </Panel>;
}
