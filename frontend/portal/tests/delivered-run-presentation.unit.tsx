// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import Engineer from '../src/pages/engineer';
import { createScope, DataScope } from '../src/session';

const id = (index: number) => '10000000-0000-0000-0000-00000000000' + index;
const [actor, workspace, task, run, operation, repository] = [id(1), id(2), id(3), id(4), id(5), id(6)] as const;
const sourceDigest = 'a'.repeat(64);
const candidateDigest = 'B'.repeat(64);
const base = '/api/v1/workspaces/' + workspace;
const revision = 'revision-1';

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function show(deliveryCompleted: boolean) {
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  const fetcher = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === base + '/backlog/' + task + '/runs/' + run) return Response.json({
      id: run, task, requester: actor, revision, mode: 'Build', state: 'Completed', reason: 'None',
      direct: { operation, repository, digest: sourceDigest },
    });
    if (path === base + '/engineering/intents/' + operation + '/candidate') return Response.json({
      deliveryCompleted, reportDigest: 'c'.repeat(64), evidence: {
        run, taskRevision: revision, baseRevisions: { [repository]: sourceDigest },
        diffDigest: candidateDigest, changedFiles: ['src/ranges.py'], checks: [{ name: 'protected', exitCode: 0 }], outstandingRisks: [],
      }, changes: [{ path: 'src/ranges.py', before: { encoding: 'utf-8', content: 'before' }, after: { encoding: 'utf-8', content: 'after' } }],
    });
    return new Response(null, { status: 404 });
  });
  render(<DataScope scope={scope}><Engineer route={{ mode: 'user', workspace, page: 'runs', args: [task, run] }} principal={actor}/></DataScope>);
  return fetcher;
}

it('retains verified candidate evidence and removes the delivery instructions after exact completion', async () => {
  const requests = show(true);
  expect(await screen.findByText(/exact reviewed candidate was applied/)).toBeTruthy();
  expect(screen.getByText(candidateDigest, { selector: 'code' })).toBeTruthy();
  expect(screen.queryByText(/Review delivery options/)).toBeNull();
  expect(requests.mock.calls.some(([url]) => String(url).endsWith('/apply'))).toBe(false);
});

it('keeps delivery guidance for a verified candidate without a completion receipt', async () => {
  show(false);
  expect(await screen.findByText(/Review delivery options/)).toBeTruthy();
  expect(screen.queryByText(/exact reviewed candidate was applied/)).toBeNull();
});

it('shows the durable block and original and successor attempts after source expiry', async () => {
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  const path = base + '/backlog/' + task + '/runs/' + run;
  const requests = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const pathname = new URL(String(input), location.origin).pathname;
    if (pathname === path) return Response.json({ id: run, task, revision, mode: 'Build', state: 'Queued', stale: true });
    if (pathname === path + '/graph') return Response.json({
      lifecycle: { state: 'Blocked', stage: 'Review', reasonCode: 'UncertainDispatch',
        remediation: 'Check the original dispatch receipt and reservation before authorizing a successor.' },
      attempts: [
        { stage: 'Review', attempt: 1, state: 'ReconciliationRequired', job: id(7), dispatch: id(8) },
        { stage: 'Review', attempt: 2, state: 'Queued', job: id(9) },
      ],
      stages: [],
    });
    return new Response(null, { status: 404 });
  });
  render(<DataScope scope={scope}><Engineer route={{ mode: 'user', workspace, page: 'runs', args: [task, run] }} principal={actor}/></DataScope>);
  fireEvent.click(await screen.findByRole('button', { name: 'Stage graph' }));
  expect(await screen.findByText('UncertainDispatch')).toBeTruthy();
  expect(screen.getByText(/Check the original dispatch receipt/)).toBeTruthy();
  const attempts = screen.getByText('Stage attempts').closest('section');
  expect(attempts).toBeTruthy();
  expect(within(attempts!).getByText('ReconciliationRequired')).toBeTruthy();
  expect(within(attempts!).getByText(id(9), { selector: 'code' })).toBeTruthy();
  expect(requests.mock.calls.some(([url]) => String(url).endsWith('/continue'))).toBe(false);
});
