import { expect, it, vi } from 'vitest';
import { record, scopedRequest } from '../src/api';

const id = (value: number) => '00000000-0000-0000-0000-' + String(value).padStart(12, '0');
const exact = '/api/v1/workspaces/' + id(1) + '/backlog/' + id(2) + '/runs/' + id(3) + '/candidate/publication/' + 'A'.repeat(64);

async function refusal(action: string, status: number, header: string) {
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async () =>
    Response.json({}, { status, headers: { 'X-Confluxor-Engineering': header } }));
  try {
    return await scopedRequest('fixture', new AbortController().signal, vi.fn())(exact + action, record, { method: 'POST' })
      .then(() => undefined, (error: unknown) => error);
  } finally {
    fetch.mockRestore();
  }
}

it.each(['/approve', '/publish'])('explains why the issue check stopped %s', async action => {
  expect(await refusal(action, 409, 'issue-changed')).toMatchObject({ status: 409, reasonCode: 'IssueChanged',
    message: 'The issue changed on GitHub after the review. Review the change, sync it, then request a new Build.' });
  expect(await refusal(action, 503, 'issue-unavailable')).toMatchObject({ status: 503, reasonCode: 'IssueUnavailable',
    message: 'The issue could not be checked on GitHub, so Confluxor stopped. Reload the page, then try again.' });
});

it('keeps the general message for other routes and for a status that does not match', async () => {
  for (const [action, status, header] of [['/reconcile', 409, 'issue-changed'], ['/publish', 503, 'issue-changed'],
    ['/approve', 409, 'issue-unavailable']] as const)
    expect(await refusal(action, status, header)).toMatchObject({ status, reasonCode: undefined });
});
