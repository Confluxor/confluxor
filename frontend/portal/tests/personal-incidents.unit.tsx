import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { PersonalIncidents } from '../src/pages/personal-incidents';
import { createScope, DataScope } from '../src/session';

const workspace = '10000000-0000-4000-8000-000000000001';
const task = '10000000-0000-4000-8000-000000000002';
const run = '10000000-0000-4000-8000-000000000003';
const evidence = '10000000-0000-4000-8000-000000000004';
const page = { workspace, task, run, coverage: 'retained-attributed-build-verification',
  suppression: 'other-events-and-unattributed-incidents-excluded', truncated: true, watermark: '2026-01-01T00:00:00Z',
  rows: [{ job: run, evidence, observedAtUtc: '2026-01-01T00:00:00Z', artifact: 'untrusted-artifact' }] };

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function show() {
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><PersonalIncidents task={task} run={run}/></DataScope>);
}

it('binds retained incident evidence to the exact workspace run and displays coverage', async () => {
  const fetch = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(Response.json(page));
  show();
  await screen.findByText(evidence, { selector: 'code' });
  expect(screen.getByText('Earlier incidents may be outside the retained window.')).toBeTruthy();
  expect(screen.queryByText('untrusted-artifact')).toBeNull();
  const target = new URL(String(fetch.mock.calls[0]?.[0]));
  expect(target.pathname).toBe('/api/v1/workspaces/' + workspace + '/self/incidents');
  expect(Object.fromEntries(target.searchParams)).toEqual({ task, run });
});

it('withholds incident evidence returned for a different run', async () => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(Response.json({ ...page, run: task }));
  show();
  await screen.findByText('Personal incidents could not be verified.');
  expect(screen.queryByText(evidence)).toBeNull();
});
