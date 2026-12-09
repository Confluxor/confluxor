import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { PersonalProviderEvidence, providerEvidence } from '../src/pages/personal-provider-evidence';
import { createScope, DataScope } from '../src/session';

const id = (n: number) => '20000000-0000-0000-0000-' + String(n).padStart(12, '0');
const [workspace, task, run] = [id(21), id(22), id(23)] as const;
const now = '2026-12-09T12:22:00+00:00';
const row = (n: number) => ({ job: id(n), dispatch: id(n + 1000), provider: 'qualified-fixture',
  model: 'pinned-model', modelRevision: 'revision-1', providerOutcome: 'Succeeded', observedAtUtc: now });
const base = { workspace, task, run, rows: [row(1)], coverage: 'operational-window-personal-run-provider-evidence',
  suppression: 'unattributed-and-other-recipients-excluded', watermark: now, nextAfter: null };
const read = (raw: unknown) => providerEvidence(raw, workspace, task, run);
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it.each([{ workspace: id(90) }, { task: id(90) }, { run: id(90) }, { watermark: 'unknown' },
  { nextAfter: id(2) }, { coverage: 'all' }, { suppression: null }, { rows: null },
  { rows: [row(2), row(1)] }, { rows: [row(1), row(1)] }, { rows: [row(1), { ...row(2), dispatch: row(1).dispatch }] },
  { rows: Array.from({ length: 66 }, (_, i) => row(i + 1)) }])
('rejects an unbound or excessive provider evidence page %#', change => expect(() => read({ ...base, ...change })).toThrow());
it.each([{ job: 'bad' }, { dispatch: null }, { provider: 'provider/path' }, { modelRevision: 'C:private' },
  { model: null }, { provider: null }, { modelRevision: null }, { providerOutcome: null }, { providerOutcome: 'Hidden' },
  { observedAtUtc: 'unknown' }])
('rejects inconsistent or undefined provider evidence details %#', change =>
  expect(() => read({ ...base, rows: [{ ...row(1), ...change }] })).toThrow());
it('preserves explicit null evidence and only projects the allowlisted fields', () => {
  const unknown = { ...row(2), provider: null, model: null, modelRevision: null, providerOutcome: null };
  expect(read({ ...base, rows: [{ ...row(1), trace: 'excluded' }, unknown] }).entries).toEqual([row(1), unknown]);
  expect(read({ ...base, rows: Array.from({ length: 65 }, (_, i) => row(i + 1)) }).entries).toHaveLength(65);
});
it('reads the assigned run and removes previously visible evidence on withdrawal', async () => {
  let authorized = true;
  let retained = true;
  const unknown = { ...row(2), provider: null, model: null, modelRevision: null, providerOutcome: null };
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const url = new URL(String(input));
    expect(url.pathname).toBe('/api/v1/workspaces/' + workspace + '/self/provider-evidence');
    expect(Object.fromEntries(url.searchParams)).toEqual({ task, run });
    return new Response(JSON.stringify({ ...base, rows: retained ? [row(1), unknown] : [] }), { status: authorized ? 200 : 404 });
  });
  const { scope } = createScope('synthetic', workspace, () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><PersonalProviderEvidence task={task} run={run}/></DataScope>);
  const refresh = () => fireEvent.click(screen.getByRole('button', { name: 'Refresh provider evidence' }));
  await screen.findByRole('table', { name: 'Personal provider evidence' });
  expect(screen.getAllByText('Unknown')).toHaveLength(4);
  retained = false;
  refresh();
  await screen.findByText('No attributable provider dispatch evidence is retained for this run.');
  retained = true;
  refresh();
  await screen.findByText('pinned-model');
  authorized = false;
  refresh();
  await screen.findByRole('alert');
  expect(screen.queryByRole('table')).toBeNull();
});
