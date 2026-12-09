import { useState } from 'react';
import { ApiError, metric, record, rows, sameId, text, version, type Row } from '../api';
import { useRead, useScope, useWorkspace } from '../session';
import { Facts, Feedback, Panel, Table } from '../ui';
import { DetailsSections, safeRows } from './data';

export function elapsed(value: Row) { return metric(value.elapsedMs); }
export function graphLayout(stages: Row[]) {
  const roles = new Map(stages.slice(0, 32).map(stage => [text(stage.role), stage] as const).filter(([role]) => role));
  const seen = new Map<string, number>();
  const visiting = new Set<string>();
  function depth(role: string): number {
    const current = seen.get(role);
    if (current != null) return current;
    const stage = roles.get(role);
    if (!stage || visiting.has(role)) return 0;
    visiting.add(role);
    const previous = Array.isArray(stage.prerequisites) ? stage.prerequisites.map(text).filter(item => roles.has(item)) : [];
    const level = previous.length ? 1 + Math.max(...previous.map(depth)) : 0;
    seen.set(role, level);
    visiting.delete(role);
    return level;
  }
  const levels = new Map<number, number>();
  return [...roles].map(([role, stage]) => {
    const level = depth(role);
    const row = levels.get(level) ?? 0;
    levels.set(level, row + 1);
    return { role, stage, x: 18 + level * 168, y: 16 + row * 65 };
  });
}
export function StageGraph({ stages }: { stages: Row[] }) {
  const [selection, setSelection] = useState<string>();
  const graph = graphLayout(stages);
  const width = Math.max(350, ...graph.map(node => node.x + 150));
  const height = Math.max(82, ...graph.map(node => node.y + 60));
  const selected = graph.find(node => node.role === selection);
  return <Panel title="Stage dependencies">
    {graph.length > 0 && <><div className="table-scroll" role="region" aria-label="Workflow stage diagram" tabIndex={0}>
      <svg className="dag" viewBox={'0 0 ' + width + ' ' + height} aria-label="Stage dependencies. Select a stage to inspect." role="group">
        {graph.flatMap(node => (Array.isArray(node.stage.prerequisites) ? node.stage.prerequisites : []).map((dependency, index) => {
          const previous = graph.find(prior => prior.role === dependency);
          return previous ? <line key={node.role + index} x1={previous.x + 138} y1={previous.y + 23} x2={node.x} y2={node.y + 23}/> : null;
        }))}
        {graph.map(({role, stage, x, y}) => {
          const label = role.slice(0, 18);
          const state = text(stage.state).slice(0, 18);
          return <a key={role} href="#stage-evidence" aria-label={label + ' ' + state + ' evidence'}
            onClick={event => { event.preventDefault(); setSelection(role); }}>
            <rect x={x} y={y} width="138" height="46" rx="7" />
            <text x={x + 8} y={y + 19}>{label}{' '}<tspan x={x + 8} y={y + 37}>{state}</tspan></text>
          </a>;
        })}
      </svg></div>
      {selected && <div id="stage-evidence"><h3>{selection} evidence</h3><Facts data={selected.stage}/></div>}</>}
    <details open><summary>Accessible stage table</summary><Table caption="Stage execution and funding" data={stages}
      columns={['role','prerequisites','state','provider','actualProvider','model','plannedFunding','funding','claims','reason'].map(key => ({ key }))}/></details>
  </Panel>;
}

export function Timing({ timings }: { timings: Row[] }) {
  const intervals = timings.slice(0, 32).map(row => ({ row, from: Date.parse(text(row.admittedAt)), until: Date.parse(text(row.terminalAt)) }))
    .filter(item => Number.isFinite(item.from) && Number.isFinite(item.until) && item.until >= item.from);
  const start = Math.min(...intervals.map(item => item.from));
  const span = Math.max(...intervals.map(item => item.until)) - start || 1;
  return <Panel title="Run timing and queue">
    {intervals.length > 0 && <svg viewBox={'0 0 640 ' + (26 * intervals.length + 12)} className="waterfall" aria-hidden="true">
      {intervals.map(({ row, from, until }, index) => <g key={index}>
        <text x="8" y={25 + 26 * index}>{text(row.job).slice(0, 8)}</text>
        <rect x={100 + 500 * (from - start) / span} y={11 + 26 * index} width={Math.max(1, 500 * (until - from) / span)} height="12" rx="3"/>
      </g>)}
    </svg>}
    <p className="meta">Intervals use retained database timestamps. Missing intervals remain in the equivalent timing table.</p>
    <Table caption="Stage and queue timing from the database clock" data={timings}/>
  </Panel>;
}
export function Investigation({ task, run }: { task: string; run: string }) {
  const workspace = useScope().workspace;
  const base = useWorkspace();
  const [cursor, setCursor] = useState(0);
  const result = useRead(base + '/observability/tasks/' + task + '/runs/' + run + '?after=' + cursor, raw => {
    const value = record(raw);
    if (value.version !== 1 || !sameId(value.workspace, workspace) || !sameId(value.run, run) ||
      !sameId(value.task, task) || !Array.isArray(value.stages) || !Array.isArray(value.events)) throw new ApiError(0, 'The returned evidence does not match this run.');
    rows(value.stages);
    rows(value.events);
    return value;
  });
  const evidence = result.error ? undefined : result.data;
  return <><Feedback error={result.error} pending={result.isPending}/>
    {evidence && <>
      <Panel title="Investigation evidence"><Facts data={{ source: evidence.source ?? null, state: evidence.state ?? null,
        revision: evidence.revision ?? null, parentElapsedMilliseconds: elapsed(evidence), retainedSpans: evidence.retainedSpans ?? null }}/></Panel>
      <StageGraph stages={safeRows(evidence.stages)}/><Timing timings={safeRows(evidence.timings)}/>
      <Panel title="Execution evidence"><DetailsSections data={evidence} keys={['effects','reviews','candidate','spans']}/></Panel>
      <Panel title="Committed run events"><Table caption="Committed run events" data={safeRows(evidence.events)}/>
        <div className="actions"><button type="button" disabled={!cursor} onClick={() => setCursor(0)}>First event page</button>
          <button type="button" disabled={!version(evidence.nextAfter) || evidence.nextAfter <= cursor} onClick={() => { if (version(evidence.nextAfter)) setCursor(evidence.nextAfter); }}>Next event page</button></div>
      </Panel></>}
  </>;
}
