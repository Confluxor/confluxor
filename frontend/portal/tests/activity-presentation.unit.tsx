// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { Usage } from '../src/pages/financial';
import { createScope, DataScope } from '../src/session';

const workspace = '10000000-0000-0000-0000-000000000002';
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('shows named Build outcomes and separates attempt counts and rates into readable tables', async () => {
  const {scope} = createScope('fixture', workspace, () => {}, new AbortController().signal);
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const url = new URL(String(input), location.origin);
    expect(url.pathname).toBe('/api/v1/workspaces/' + workspace + '/activity/self');
    expect(url.searchParams.get('fromUtc')).toMatch(/T00:00:00Z$/);
    expect(url.searchParams.get('toUtc')).toMatch(/T00:00:00Z$/);
    return Response.json({ currency:'USD', providerSettledUsd:0, modes:[{
      mode:1, distinctRequested:2, distinctProduced:1, distinctCompleted:1, clarifiedRequests:0,
      dispatchIntents:2, confirmedAttempts:2, retries:0, unknownAttemptCount:0, knownOutcomes:2,
      failedOutcomes:1, failureRate:0.5, clarificationRate:0, meanSecondsToOutcome:17,
    }] });
  });
  render(<DataScope scope={scope}><Usage personal/></DataScope>);
  const outcomes = await screen.findByRole('table', { name:'Task outcomes by execution mode' });
  expect(within(outcomes).getByRole('row', { name:'Build 2 1 1 0' })).toBeTruthy();
  expect(within(outcomes).getAllByRole('columnheader').map(header => header.textContent))
    .toEqual(['Execution mode','Requested','Results produced','Completed','Clarified']);
  expect(within(outcomes).queryByText('distinctProduced')).toBeNull();
  const attempts = screen.getByText('Execution attempts').parentElement as HTMLDetailsElement;
  attempts.open = true;
  const attemptTable = within(attempts).getByRole('table', { name:'Execution attempts by mode' });
  expect(within(attemptTable).getByRole('row', { name:'Build 2 2 0 0' })).toBeTruthy();
  const metrics = screen.getByText('Outcome metrics').parentElement as HTMLDetailsElement;
  metrics.open = true;
  const metricTable = within(metrics).getByRole('table', { name:'Outcome metrics by execution mode' });
  expect(within(metricTable).getByRole('columnheader', { name:'Mean time to outcome (seconds)' })).toBeTruthy();
  expect(within(metricTable).getByRole('row', { name:'Build 2 1 0.5 0 17' })).toBeTruthy();
});
