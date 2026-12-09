import { useState } from 'react';
import { ApiError, digest, record, rows, sameId, uuid, version, type Row } from '../api';
import { useAction, useRead } from '../session';
import { Confirm, Facts, Feedback, Panel, Table } from '../ui';

const prefix = '/api/v1/configuration/installation/';
const invalid = () => new ApiError(0, 'Engineering configuration could not be verified.');
const identifier = (value: unknown): value is string =>
  typeof value === 'string' && /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(value);

function option(raw: unknown, execution: boolean) {
  const item = record(raw);
  const { generation, revision, mechanism, partitionSize } = item;
  if (!uuid(generation) || !digest(revision)) throw invalid();
  if (execution) {
    if (typeof mechanism !== 'string' || !version(partitionSize) || partitionSize > 32 ||
        !['declarative', 'windows-isolated'].some(name => mechanism === name + (partitionSize ? '-parallel-author' : ''))) throw invalid();
    return { generation, revision, bindings: [], order: { priority: mechanism, preferredProvider: null } };
  }
  const bindings = rows(item.roleBindings).map(row => {
    if (!identifier(row.role) || !identifier(row.provider) || !(row.model === null || identifier(row.model))) throw invalid();
    return { role: row.role, provider: row.provider, model: row.model };
  });
  const order = item.routeOrder === null ? null : record(item.routeOrder);
  if (bindings.length > 128 || order && (!identifier(order.priority) ||
    !(order.preferredProvider === null || identifier(order.preferredProvider)))) throw invalid();
  return { generation, revision, bindings, order };
}

export function routingView(raw: unknown, execution = false) {
  const page = record(raw);
  const { expectedVersion, loadedVersion, inventory, selectedGeneration, runningGeneration } = page;
  if (page.version !== 1 || page.profile !== 'engineering' || !version(expectedVersion) || !version(loadedVersion) ||
      loadedVersion > expectedVersion || !digest(inventory) || !uuid(selectedGeneration) || !uuid(runningGeneration)) throw invalid();
  const running = option(execution ? page.running : { generation: runningGeneration, revision: page.runningRevision,
    roleBindings: page.roleBindings, routeOrder: page.routeOrder }, execution);
  const choices = rows(page.choices).map(item => option(item, execution));
  if (!sameId(running.generation, runningGeneration) || choices.length > 15 ||
      new Set(choices.map(item => item.generation.toLowerCase())).size !== choices.length ||
      choices.some(item => sameId(item.generation, selectedGeneration))) throw invalid();
  return { expectedVersion, loadedVersion, inventory, selectedGeneration, running, choices };
}

export function executionView(raw: unknown) {
  const source = record(raw);
  const { operatingSystem, architecture, topology, managementReady, readinessScope } = source;
  if (!identifier(operatingSystem) || !identifier(architecture) ||
      !identifier(topology) || readinessScope !== 'management-listener' || typeof managementReady !== 'boolean') throw invalid();
  return { ...routingView(source, true), host: { operatingSystem, architecture, topology, readinessScope, managementReady } };
}

type Routing = ReturnType<typeof routingView>;
type Choice = Routing['choices'][number];

function RoutingActions({ state, actor, family, route }: { state: Routing; actor: string; family: string; route: string }) {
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
    <label>Approved {family} variant<select value={target} onChange={event => setTarget(event.target.value)} disabled={effect.busy}>
      <option value="">Select a {family} variant</option>
      {state.choices.map(item => <option key={item.generation} value={item.generation}>{String(item.order?.priority ?? 'Explicit routes')} · {item.generation}</option>)}
    </select></label>
    {choice && <>
      {family === 'routing' && <Table caption="Proposed role bindings" data={choice.bindings} columns={[{key:'role'},{key:'provider'},{key:'model'}]}/>}
      <Confirm label={'Declare ' + family + ' variant'} action={() => submit('declare', choice)} disabled={effect.busy}>
        <p>Record consent for this exact {family} variant.</p>
      </Confirm>
      {declaration && <Confirm label={'Activate ' + family + ' variant'} action={() => submit('activate', choice)} disabled={effect.busy}>
        <p>Apply the declared variant when the Worker restarts.</p>
      </Confirm>}
    </>}
    {effect.result && <p role="status">Recorded {family} version {effect.result.version}.</p>}
    <Feedback pending={effect.busy} error={effect.error}/>
  </>;
}

export function EngineeringRouting({ manage, actor, execution = false }: { manage: boolean; actor: string; execution?: boolean }) {
  const family = execution ? 'execution' : 'routing';
  const route = prefix + family + '/engineering';
  const view = useRead<Routing & { host?: Row }>(route, execution ? executionView : routingView);
  const state = view.error ? undefined : view.data;
  return <Panel title={execution ? 'Engineering execution' : 'Engineering routing'} actions={<button type="button"
    disabled={view.isFetching} onClick={() => void view.refetch()}>Refresh {family}</button>}>
    <Feedback pending={view.isPending} error={view.error}/>
    {state && <>
      <Facts data={state.host ? { mechanism: String(state.running.order?.priority), ...state.host,
        loadedVersion: state.loadedVersion } : { priority: String(state.running.order?.priority ?? 'Explicit routes'),
        preferredProvider: state.running.order?.preferredProvider ?? null, loadedVersion: state.loadedVersion }}/>
      {!execution && <Table caption="Running role bindings" data={state.running.bindings} columns={[{key:'role'},{key:'provider'},{key:'model'}]}/>}
      {state.running.generation !== state.selectedGeneration && <p>The selected {family} variant awaits Worker restart.</p>}
      {manage && <RoutingActions state={state} actor={actor} family={family} route={route}/>}
    </>}
  </Panel>;
}
