// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import Engineer from '../src/pages/engineer';
import { createScope, DataScope } from '../src/session';

const id = (suffix: number) => '10000000-0000-0000-0000-00000000000' + suffix;
const [actor, workspace, task, run, operation, repository] = [id(1), id(2), id(3), id(4), id(5), id(6)] as const;
const source = 'a'.repeat(64);
const digest = 'B'.repeat(64);
const revision = 'fixture-v1';
const root = '/api/v1/workspaces/' + workspace;
const runPath = root + '/backlog/' + task + '/runs/' + run;
const reviewPath = root + '/engineering/intents/' + operation + '/candidate';

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function show(view: 'authorized' | 'foreign' | 'mismatched') {
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  const transport = vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === runPath) return Response.json({
      id: run, task, requester: view === 'foreign' ? id(7) : actor,
      revision, mode: 'Build', state: 'Completed', reason: 'None',
      ...(view !== 'foreign' ? { importedCandidate: { operation, repository, digest: source } } : {}),
    });
    if (path === reviewPath) return Response.json({
      reportDigest: 'c'.repeat(64), evidence: {
        run, taskRevision: revision, baseRevisions: { [repository]: view === 'mismatched' ? 'd'.repeat(64) : source },
        diffDigest: digest, changedFiles: ['src/ranges.py'], checks: [{ name: 'protected', exitCode: 0 }], outstandingRisks: [],
      },
      changes: [{ path: 'src/ranges.py', before: { encoding: 'utf-8', content: 'before' }, after: { encoding: 'utf-8', content: 'after' } }],
    });
    return new Response(null, { status: 404 });
  });
  render(<DataScope scope={scope}><Engineer route={{ mode: 'user', workspace, page: 'runs', args: [task, run] }} principal={actor}/></DataScope>);
  return transport;
}

it('opens the exact protected imported intent review without local delivery or publication requests', async () => {
  const requests = show('authorized');
  expect(await screen.findByText(digest, { selector: 'code' })).toBeTruthy();
  expect(screen.getByRole('link', { name: 'Open source task' })).toBeTruthy();
  expect(screen.queryByText(/Review delivery options/)).toBeNull();
  expect(requests.mock.calls.map(([input]) => new URL(String(input), location.origin).pathname)).toContain(reviewPath);
  expect(requests.mock.calls.some(([input]) => /\/publication|\/apply/.test(String(input)))).toBe(false);
});

it('does not request the protected candidate when the server withholds the requester binding', async () => {
  const requests = show('foreign');
  expect(await screen.findByRole('heading', { name: 'Build run' })).toBeTruthy();
  expect(screen.queryByRole('heading', { name: 'Verified local candidate' })).toBeNull();
  expect(requests.mock.calls.some(([input]) => String(input).endsWith('/candidate'))).toBe(false);
});

it('refuses protected review tied to a different source digest', async () => {
  show('mismatched');
  expect(await screen.findByText('The candidate could not be verified against the captured intent.')).toBeTruthy();
  expect(screen.queryByText(digest, { selector: 'code' })).toBeNull();
});
