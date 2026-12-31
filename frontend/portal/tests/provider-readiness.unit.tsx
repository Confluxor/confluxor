import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { ProviderReadiness, ProviderReadinessNotice, providerReadiness } from '../src/pages/provider-readiness';
import { createScope, DataScope } from '../src/session';

const workspace = '12000000-0000-0000-0000-000000000002', other = '12000000-0000-0000-0000-000000000003';
const now = '2026-01-02T03:04:05.1234567+00:00', later = '2026-01-02T03:09:05+00:00', earlier = '2026-01-02T03:04:00+00:00';
type Check = { check: string; status: string; reason: string | null; observedAtUtc: string; expiresAtUtc: string | null };
const row = (check: string, expiresAtUtc: string | null = null): Check => ({ check, status: 'verified', reason: null, observedAtUtc: now, expiresAtUtc });
const passed = () => [row('registration'), row('dispatch-control'), row('workspace-policy'), row('model-route', later),
  row('model-qualification', later), row('credential-custody'), row('transport', later), row('execution-capacity'), row('spending-limit'),
  row('member-allowance'), { ...row('live-provider-run'), status: 'live-qualification-pending', reason: 'external-run-required' }];
const inProcess = ['model-route', 'model-qualification', 'credential-custody', 'transport', 'spending-limit', 'live-provider-run'];
const offline = (kept: string[] = []) => ({ ...provider('verified'), funding: 'Local', checks: passed().map(item =>
  inProcess.includes(item.check) && !kept.includes(item.check) ? { ...row(item.check), status: 'not-required' } : item) });
function provider(status = 'live-qualification-pending', change?: Partial<Check> & { check: string }) {
  return { provider: 'fixture', model: 'model-v1' as string | null, funding: 'MeteredMonetary', status,
    checks: passed().map(item => item.check === change?.check ? { ...item, ...change } : item) };
}
const view = (...providers: ReturnType<typeof provider>[]) => ({ version: 1, workspace, observedAtUtc: now, providers, installation: [{
  check: 'providers-installed', status: providers.length ? 'configured' : 'unavailable',
  reason: providers.length ? null : 'no-provider-installed', observedAtUtc: now, expiresAtUtc: null as string | null }] });
const reply = (data: unknown, status = 200) => new Response(JSON.stringify(data), { status });

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function mount(answer: () => Response, notice = false) {
  const calls: string[] = [];
  const signedOut = vi.fn();
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, options) => {
    calls.push((options?.method ?? 'GET') + ' ' + new URL(String(input)).pathname);
    return answer();
  });
  const { scope } = createScope('synthetic', workspace, signedOut, new AbortController().signal);
  render(<DataScope scope={scope}>{notice ? <ProviderReadinessNotice workspace={workspace}/> : <ProviderReadiness workspace={workspace}/>}</DataScope>);
  return { calls, signedOut };
}

const cases: [string, string, string, string | null, string][] = [
  ['registration', 'route-unavailable', 'unavailable', null, 'Open installation administration'],
  ['dispatch-control', 'dispatch-stopped', 'unavailable', null, 'Open installation administration'],
  ['dispatch-control', 'provider-stopped', 'unavailable', null, 'Open installation administration'],
  ['workspace-policy', 'restricted-by-workspace', 'unavailable', null, 'Open workspace overview'],
  ['model-route', 'model-not-configured', 'unavailable', null, 'Open installation administration'],
  ['model-route', 'route-not-qualified', 'unavailable', null, 'Open installation administration'],
  ['model-route', 'route-expired', 'stale', earlier, 'Open installation administration'],
  ['model-qualification', 'qualification-missing', 'unavailable', null, 'Open installation administration'],
  ['model-qualification', 'qualification-expired', 'stale', earlier, 'Open installation administration'],
  ['credential-custody', 'credential-not-enrolled', 'unavailable', null, 'Open installation administration'],
  ['workspace-policy', 'funding-restricted', 'unavailable', null, 'Open workspace overview'],
  ['workspace-policy', 'model-restricted', 'unavailable', null, 'Open workspace overview'],
  ['credential-custody', 'credential-withdrawn', 'unavailable', null, 'Open installation administration'],
  ['credential-custody', 'custody-check-failed', 'unavailable', null, 'Open installation administration'],
  ['credential-custody', 'credential-expired', 'stale', earlier, 'Open installation administration'],
  ['execution-capacity', 'installation-capacity-missing', 'unavailable', null, 'Open installation administration'],
  ['execution-capacity', 'capacity-exhausted', 'unavailable', null, 'Open installation administration'],
  ['spending-limit', 'installation-spending-limit-missing', 'unavailable', null, 'Open installation administration'],
  ['spending-limit', 'workspace-spending-limit-missing', 'unavailable', null, 'Open budgets and usage'],
  ['spending-limit', 'spending-limit-exhausted', 'unavailable', null, 'Open budgets and usage'],
  ['spending-limit', 'funding-not-declared', 'unavailable', null, 'Open installation administration'],
  ['credential-custody', 'custody-not-verified', 'configured', null, 'Open installation administration'],
  ['transport', 'transport-not-verified', 'unavailable', null, 'Open installation administration'],
  ['transport', 'route-expired', 'stale', earlier, 'Open installation administration'],
  ['member-allowance', 'allowance-not-recorded', 'unavailable', null, 'Open budgets and usage'],
  ['member-allowance', 'allowance-exhausted', 'unavailable', null, 'Open budgets and usage'],
  ['member-allowance', 'funding-not-declared', 'unavailable', null, 'Open installation administration'],
];
it('explains every readiness reason with one place to correct it', async () => {
  let current: unknown;
  mount(() => reply(current));
  for (const [index, [check, reason, status, expiresAtUtc, link]] of cases.entries()) {
    current = view(provider(status, { check, reason, status, expiresAtUtc }));
    fireEvent.click(await screen.findByRole('button', { name: index ? 'Recheck provider readiness' : 'Check provider readiness' }));
    await waitFor(() => expect(screen.getAllByRole('link').map(item => item.textContent)).toEqual([link]));
    await waitFor(() => expect((screen.getByRole('button') as HTMLButtonElement).disabled).toBe(false));
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByText('Live qualification pending', { selector: 'h3 *' })).toBeNull();
  }
});

it('labels complete local evidence as pending live qualification and never as ready', async () => {
  const { calls } = mount(() => reply(view(provider())));
  expect(calls).toEqual([]);
  fireEvent.click(screen.getByRole('button', { name: 'Check provider readiness' }));
  await screen.findByText('Live qualification pending', { selector: 'h3 *' });
  expect(screen.getByText(/No live provider run is recorded/)).toBeTruthy();
  expect(screen.getByText(/It contacts the provider and can cost money/)).toBeTruthy();
  expect(screen.queryByText(/ready/i, { selector: '.badge' })).toBeNull();
  expect(calls).toEqual(['GET /api/v1/configuration/workspaces/' + workspace + '/providers/readiness']);
});

it('replaces a blocked result after correction and removes it when access is withdrawn', async () => {
  let answer = () => reply(view(provider('unavailable', { check: 'member-allowance', status: 'unavailable', reason: 'allowance-not-recorded' })));
  const { signedOut } = mount(() => answer());
  fireEvent.click(screen.getByRole('button'));
  await screen.findByText(/No allowance is recorded for you/);
  answer = () => reply(view(provider()));
  fireEvent.click(screen.getByRole('button', { name: 'Recheck provider readiness' }));
  await screen.findByText('Live qualification pending', { selector: 'h3 *' });
  expect(screen.queryByText(/No allowance is recorded for you/)).toBeNull();
  answer = () => reply({}, 403);
  await waitFor(() => expect((screen.getByRole('button') as HTMLButtonElement).disabled).toBe(false));
  fireEvent.click(screen.getByRole('button', { name: 'Recheck provider readiness' }));
  await screen.findByRole('alert');
  expect(screen.queryByText('fixture')).toBeNull();
  expect(signedOut).not.toHaveBeenCalled();
});

it('explains an installation without providers', async () => {
  mount(() => reply(view()));
  fireEvent.click(screen.getByRole('button'));
  await screen.findByText(/No provider is installed/);
  expect(screen.queryByRole('table')).toBeNull();
});

it.each([
  { ...view(provider()), version: 2 }, { ...view(provider()), workspace: other }, { ...view(provider()), endpoint: 'https://private.invalid' },
  { ...view(provider()), installation: [] }, { ...view(), installation: view(provider()).installation },
  view(provider('verified')), view(provider('ready')),
  view(provider('live-qualification-pending', { check: 'credential-custody', status: 'configured', reason: 'custody-not-verified' })),
  view(provider('configured', { check: 'registration', status: 'configured' })),
  view(provider('unavailable', { check: 'registration', status: 'unavailable', reason: 'allowance-not-recorded' })),
  view(provider('unavailable', { check: 'registration', status: 'unavailable', reason: 'toString' })),
  view(provider('live-qualification-pending', { check: 'transport', expiresAtUtc: earlier })),
  view(provider('live-qualification-pending', { check: 'transport', expiresAtUtc: null })),
  view(provider('stale', { check: 'transport', status: 'stale', reason: 'route-expired', expiresAtUtc: later })),
  view(provider(), provider()), view({ ...provider(), funding: 'Free' }), view({ ...provider(), provider: '/private/key' }),
  view({ ...provider(), checks: passed().slice(1) }), view({ ...provider(), checks: passed().reverse() }),
  view(offline(['transport'])), view(offline(['live-provider-run'])),
  view(provider('live-qualification-pending', { check: 'registration', status: 'not-required' })),
  view(provider('verified', { check: 'live-provider-run', status: 'verified', reason: null })),
  view(provider('live-qualification-pending', { check: 'credential-custody', expiresAtUtc: earlier })),
])('rejects an inconsistent or unknown readiness response %#', raw => {
  expect(() => providerReadiness(raw, workspace)).toThrow();
});

it('shows an in-process provider as verified without claiming live qualification', async () => {
  mount(() => reply(view(offline())));
  fireEvent.click(screen.getByRole('button'));
  await screen.findByText('Verified', { selector: 'h3 *' });
  expect(screen.getByText(/does not prove that a live provider works/)).toBeTruthy();
  expect(screen.getAllByText('Not required')).toHaveLength(inProcess.length);
  expect(screen.queryByText('Live qualification pending')).toBeNull();
});

it.each([[403, /sign in again/], [404, /installation grant to manage its providers/], [503, /could not confirm the current installation state/]])(
  'tells an administrator what to correct after status %i', async (status, message) => {
    const { signedOut } = mount(() => reply({}, status));
    fireEvent.click(screen.getByRole('button'));
    expect((await screen.findByRole('alert')).textContent).toMatch(message);
    expect(screen.queryByRole('table')).toBeNull();
    expect(signedOut).not.toHaveBeenCalled();
  });

it('summarizes providers before submission without deciding admission', async () => {
  const { calls } = mount(() => reply(view(provider('unavailable', { check: 'workspace-policy', status: 'unavailable', reason: 'restricted-by-workspace' }))), true);
  expect(calls).toEqual([]);
  fireEvent.click(screen.getByRole('button', { name: 'Check providers before submitting' }));
  expect(within(await screen.findByRole('listitem')).getByText('Unavailable')).toBeTruthy();
  expect(screen.getByText(/The server checks every submission again/)).toBeTruthy();
  expect(screen.getByRole('link').getAttribute('href')).toBe('/console/admin/' + workspace + '/overview');
});

it.each([403, 404])('directs a member without provider access to an administrator after status %i', async status => {
  const { signedOut } = mount(() => reply({}, status), true);
  fireEvent.click(screen.getByRole('button'));
  await screen.findByText(/contact your workspace administrator/);
  expect(screen.queryByRole('alert')).toBeNull();
  expect(screen.queryByRole('list')).toBeNull();
  expect(signedOut).not.toHaveBeenCalled();
});

it('decodes an unavailable custody-check-failed refusal even when expiresAtUtc is in the future', () => {
  const decoded = providerReadiness(
    view(provider('unavailable', {
      check: 'credential-custody',
      status: 'unavailable',
      reason: 'custody-check-failed',
      expiresAtUtc: later,
    })),
    workspace,
  );
  expect(decoded.providers[0]!.status).toBe('unavailable');
  const custody = decoded.providers[0]!.checks.find(item => item.name === 'credential-custody')!;
  expect(custody.status).toBe('unavailable');
  expect(custody.expiresAtUtc).toBe(later);
  expect(custody.finding?.remedy).toBeTruthy();
});
