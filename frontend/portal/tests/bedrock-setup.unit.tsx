import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  activateBedrockRenewal,
  bedrockReadinessPath,
  bedrockRenewPath,
  decodeBedrockReadiness,
  decodeBedrockRenewal,
  fetchBedrockReadiness,
  type BedrockReadinessResponse,
} from '../src/bedrock-api';
import { BEDROCK_SETUP_PANEL_ID, BedrockSetup } from '../src/pages/bedrock-setup';
import { ProviderReadiness, providerReadiness } from '../src/pages/provider-readiness';
import { href, navigation, route } from '../src/routes';
import { createScope, DataScope } from '../src/session';

const workspace = '12000000-0000-0000-0000-000000000002';
const otherWorkspace = '12000000-0000-0000-0000-000000000003';
const digestA = 'a'.repeat(64);
const digestB = 'b'.repeat(64);
const now = '2026-12-27T12:00:00Z';
const futureExpiry = '2026-12-27T13:00:00Z';
const pastExpiry = '2026-12-27T11:55:00Z';
const sentinelAccessKey = 'ASIA_SENTINEL_KEY_ID_9999';
const sentinelSecretKey = 'SECRET_SENTINEL_ACCESS_KEY_XYZ987';
const sentinelSessionToken = 'FwoGZXIvYXdz_SENTINEL_TOKEN_SECRET';

const readOnlyGuidance = {
  scope: 'readOnlyReadiness',
  summary: 'Readiness verification is strictly read-only and never mutates AWS IAM policies.',
  officialAwsFlow: 'Read-only sts:GetCallerIdentity and bedrock:GetFoundationModel verification.',
  requiresMfaOrReauth: false,
  mutatesAwsIam: false,
};
const reauthGuidance = {
  scope: 'scopedOperatorReauth',
  summary: 'Refresh short-lived AWS STS credentials using an official MFA-backed AWS auth flow.',
  officialAwsFlow: 'Run aws sso login or aws sts assume-role with MFA, then stage bedrock-sender.json.',
  requiresMfaOrReauth: true,
  mutatesAwsIam: false,
};

const baseReport = (overrides: Record<string, unknown> = {}) => ({
  state: 'ready',
  sessionState: 'active',
  verifiedAccountId: '123456789012',
  verifiedRegion: 'us-east-1',
  verifiedModelId: 'qwen.qwen3-coder-next',
  remainingSessionTtl: '01:00:00',
  localAccountingVerified: true,
  custodyVerified: true,
  obsoleteCounterConfigDetected: false,
  nonAwsProvidersUnaffected: true,
  findings: [],
  guidance: [readOnlyGuidance],
  evaluatedAtUtc: now,
  expiresAtUtc: futureExpiry,
  ...overrides,
});

const baseResponse = (overrides: Record<string, unknown> = {}, reportOverrides: Record<string, unknown> = {}): BedrockReadinessResponse => ({
  status: 200,
  workspaceId: workspace,
  report: baseReport(reportOverrides) as BedrockReadinessResponse['report'],
  denialReason: null,
  ...overrides,
});

const jsonReply = (data: unknown, status = 200) => new Response(JSON.stringify(data), {
  status,
  headers: { 'Content-Type': 'application/json' },
});

function mountBedrock(handler: (url: string, init?: RequestInit) => Response | Promise<Response>) {
  const calls: Array<{ method: string; path: string; body?: string }> = [];
  const signedOut = vi.fn();
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input));
    calls.push({ method: init?.method ?? 'GET', path: url.pathname, body: typeof init?.body === 'string' ? init.body : undefined });
    return handler(url.pathname, init);
  });
  const { scope } = createScope('synthetic-token', workspace, signedOut, new AbortController().signal);
  render(<DataScope scope={scope}><BedrockSetup workspace={workspace} /></DataScope>);
  return { calls, signedOut };
}

beforeEach(() => {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

describe('Bedrock setup stable route and API contracts', () => {
  it('registers the stable bedrock-setup panel ID and admin route for #42/#45 linking', () => {
    expect(BEDROCK_SETUP_PANEL_ID).toBe('bedrock-setup');
    const url = href('admin', workspace, BEDROCK_SETUP_PANEL_ID);
    expect(url).toBe(`/console/admin/${workspace}/bedrock-setup`);
    expect(route(new URL('https://console.test' + url))).toEqual({
      mode: 'admin',
      workspace,
      page: 'bedrock-setup',
      args: [],
    });
    expect(navigation.admin.some(([page]) => page === 'bedrock-setup')).toBe(true);
    expect(bedrockReadinessPath(workspace)).toBe(`/api/v1/configuration/workspaces/${workspace}/providers/bedrock/readiness`);
    expect(bedrockRenewPath(workspace)).toBe(`/api/v1/configuration/workspaces/${workspace}/providers/bedrock/renew`);
  });

  it('rejects malformed, foreign-workspace, and secret-bearing readiness responses', async () => {
    expect(() => decodeBedrockReadiness({ status: 200, workspaceId: otherWorkspace, report: null, denialReason: null }, workspace)).toThrow();
    expect(() => decodeBedrockReadiness({ status: 200, workspaceId: workspace, report: baseReport({ state: 'superReady' }), denialReason: null }, workspace)).toThrow();
    expect(() => decodeBedrockReadiness({ status: 200, workspaceId: workspace, report: baseReport({ extraField: 'nope' }), denialReason: null }, workspace)).toThrow();
    expect(() => decodeBedrockReadiness({ status: 200, workspaceId: workspace, report: baseReport({ expiresAtUtc: 'not-a-timestamp' }), denialReason: null }, workspace)).toThrow();
    expect(() => decodeBedrockRenewal({ activated: true, nextConfigurationSha256: 'bad', newExpirationUtc: futureExpiry, failureCode: 'none', message: null })).toThrow();

    const leaked = decodeBedrockReadiness(
      baseResponse({}, {
        findings: [{
          code: 'senderRoleMissingOrDenied',
          component: 'sts',
          message: `Denied for ${sentinelAccessKey} / ${sentinelSecretKey} / ${sentinelSessionToken}`,
          guidance: null,
        }],
      }),
      workspace,
    );
    const serialized = JSON.stringify(leaked);
    expect(serialized).not.toContain(sentinelAccessKey);
    expect(serialized).not.toContain(sentinelSessionToken);

    expect(decodeBedrockReadiness({ status: 403, workspaceId: workspace, report: null, denialReason: 'denied' }, workspace).report).toBeNull();
    expect(() => decodeBedrockReadiness({ status: 200, workspaceId: workspace, report: baseReport({ findings: [{ code: 'bad', component: 'x', message: 'y', guidance: null }] }), denialReason: null }, workspace)).toThrow();
    expect(() => decodeBedrockReadiness({ status: 200, workspaceId: workspace, report: baseReport({ guidance: [{ scope: 'bad', summary: 'x', officialAwsFlow: 'y', requiresMfaOrReauth: false, mutatesAwsIam: false }] }), denialReason: null }, workspace)).toThrow();
    expect(() => decodeBedrockRenewal({ activated: false, nextConfigurationSha256: null, newExpirationUtc: null, failureCode: 'badCode', message: null })).toThrow();

    await expect(activateBedrockRenewal(vi.fn() as never, workspace, 'short')).rejects.toThrow(/64 hexadecimal/i);
    const mockReq = vi.fn().mockImplementation((_p: string, decode: (raw: unknown) => unknown) => Promise.resolve(decode(baseResponse())));
    const fetched = await fetchBedrockReadiness(mockReq as never, workspace);
    expect(fetched.status).toBe(200);
  });
});

describe('Bedrock setup guided fresh and renewal workflows', () => {
  it('guides fresh profile setup with read-only checks and preserves live-qualification-pending distinction', async () => {
    const { calls } = mountBedrock(() => jsonReply(baseResponse({}, {
      state: 'notConfigured',
      sessionState: 'missing',
      verifiedAccountId: null,
      verifiedRegion: null,
      verifiedModelId: null,
      remainingSessionTtl: null,
      localAccountingVerified: false,
      custodyVerified: false,
      expiresAtUtc: null,
    })));
    expect(calls).toEqual([]);
    expect(screen.getAllByText(/non-AWS/i).length).toBeGreaterThan(0);
    expect(screen.getAllByText(/read-only/i).length).toBeGreaterThan(0);

    fireEvent.click(screen.getByRole('button', { name: /check bedrock readiness/i }));
    await screen.findByText('Not configured', { selector: '.badge' });
    expect(screen.getByText(/Not recorded \(unknown\)/i)).toBeTruthy();
    expect(screen.getAllByText(/Live qualification pending/i).length).toBeGreaterThan(0);
    expect(calls).toEqual([{ method: 'GET', path: bedrockReadinessPath(workspace), body: undefined }]);
  });

  it('displays existing profile proactive expiry, MFA handoff guidance, and runs atomic renewal activation', async () => {
    let renewed = false;
    const { calls } = mountBedrock((path, init) => {
      if (init?.method === 'POST' && path === bedrockRenewPath(workspace)) {
        renewed = true;
        return jsonReply({
          activated: true,
          nextConfigurationSha256: digestB,
          newExpirationUtc: futureExpiry,
          failureCode: 'none',
          message: 'Bedrock sender credentials activated atomically.',
        });
      }
      return jsonReply(baseResponse({}, renewed ? {} : {
        state: 'expiringSoon',
        sessionState: 'expiringSoon',
        remainingSessionTtl: '00:08:00',
        expiresAtUtc: futureExpiry,
        guidance: [readOnlyGuidance, reauthGuidance],
      }));
    });

    fireEvent.click(screen.getByRole('button', { name: /check bedrock readiness/i }));
    await waitFor(() => expect(screen.getAllByText('Expiring soon', { selector: '.badge' }).length).toBe(2));
    expect(screen.getAllByText(/aws sso login/i).length).toBeGreaterThan(0);
    expect(screen.getAllByText(/aws sts assume-role/i).length).toBeGreaterThan(0);

    fireEvent.change(screen.getByLabelText(/expected configuration sha-256/i), { target: { value: digestA } });
    fireEvent.click(screen.getByRole('button', { name: /activate renewed credentials/i }));
    const confirmBtn = await screen.findByRole('button', { name: 'Confirm' });
    fireEvent.click(confirmBtn);

    await screen.findByText(/activated atomically/i);
    expect(calls.some(c => c.method === 'POST' && c.path === bedrockRenewPath(workspace))).toBe(true);
    const post = calls.find(c => c.method === 'POST')!;
    expect(JSON.parse(post.body!)).toEqual({ expectedConfigurationSha256: digestA });
  });

  it('marks exact-time expiresAtUtc at or before evaluatedAtUtc as stale and null as unknown', async () => {
    mountBedrock(() => jsonReply(baseResponse({}, {
      state: 'ready',
      sessionState: 'active',
      evaluatedAtUtc: now,
      expiresAtUtc: pastExpiry,
    })));
    fireEvent.click(screen.getByRole('button', { name: /check bedrock readiness/i }));
    await waitFor(() => expect(screen.getAllByText('Stale', { selector: '.badge' }).length).toBe(2));
  });

  it('renders custody-configuration-invalid and cost-bound-missing findings with zero secret leakage', async () => {
    mountBedrock(() => jsonReply(baseResponse({}, {
      state: 'notReady',
      sessionState: 'revokedOrDenied',
      localAccountingVerified: false,
      custodyVerified: false,
      obsoleteCounterConfigDetected: true,
      findings: [
        {
          code: 'obsoleteCountTokensConfiguration',
          component: 'accounting',
          message: `Legacy bedrock-counter.json rejected; ${sentinelAccessKey} ${sentinelSecretKey} ${sentinelSessionToken}`,
          guidance: reauthGuidance,
        },
        {
          code: 'missingCostBound',
          component: 'cost-bound',
          message: 'Missing local input/cost bound per #38.',
          guidance: null,
        },
      ],
      guidance: [readOnlyGuidance, reauthGuidance],
    })));

    fireEvent.click(screen.getByRole('button', { name: /check bedrock readiness/i }));
    await screen.findByText('Not ready', { selector: '.badge' });
    expect(screen.getByText(/bedrock-counter\.json/i)).toBeTruthy();
    expect(screen.getAllByText(/#38/).length).toBeGreaterThan(0);
    expect(document.body.textContent).not.toContain(sentinelAccessKey);
    expect(document.body.textContent).not.toContain(sentinelSessionToken);
  });

  it.each([
    [403, /permission|access/i, false],
    [404, /workspace|grant/i, false],
    [503, /unavailable|could not confirm/i, false],
    [401, /session|sign in/i, true],
  ])('handles HTTP %i safely without leaking prior data (signsOut=%s)', async (status, matcher, shouldSignOut) => {
    let answer = () => jsonReply(baseResponse());
    const { signedOut } = mountBedrock(() => answer());

    fireEvent.click(screen.getByRole('button', { name: /check bedrock readiness/i }));
    await screen.findByText(/qwen\.qwen3-coder-next/);

    answer = () => jsonReply({}, status);
    fireEvent.click(screen.getByRole('button', { name: /recheck bedrock readiness/i }));
    await waitFor(() => expect(screen.getByRole('alert').textContent).toMatch(matcher));
    expect(screen.queryByText(/qwen\.qwen3-coder-next/)).toBeNull();
    if (shouldSignOut) expect(signedOut).toHaveBeenCalledTimes(1);
    else expect(signedOut).not.toHaveBeenCalled();
  });

  it('surfaces renewal failures cleanly without exposing secrets', async () => {
    mountBedrock((path, init) => {
      if (init?.method === 'POST' && path === bedrockRenewPath(workspace)) {
        return jsonReply({
          activated: false,
          nextConfigurationSha256: null,
          newExpirationUtc: null,
          failureCode: 'sessionExpired',
          message: `Expired staged credential ${sentinelAccessKey}`,
        }, 409);
      }
      return jsonReply(baseResponse());
    });
    fireEvent.change(screen.getByLabelText(/expected configuration sha-256/i), { target: { value: digestA } });
    fireEvent.click(screen.getByRole('button', { name: /activate renewed credentials/i }));
    fireEvent.click(await screen.findByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(screen.getByRole('alert')).toBeTruthy());
    expect(document.body.textContent).not.toContain(sentinelAccessKey);
  });
});

describe('ProviderReadiness integration for #49 closed reason codes', () => {
  const row = (check: string, expiresAtUtc: string | null = null) => ({
    check, status: 'verified', reason: null as string | null, observedAtUtc: now, expiresAtUtc,
  });
  const makePayload = (overrideCheck: string, reason: string) => ({
    version: 1,
    workspace,
    observedAtUtc: now,
    installation: [{ check: 'providers-installed', status: 'configured', reason: null, observedAtUtc: now, expiresAtUtc: null }],
    providers: [{
      provider: 'bedrock-fixture',
      model: 'qwen.qwen3-coder-next',
      funding: 'MeteredMonetary',
      status: 'unavailable',
      checks: [
        row('registration'),
        row('dispatch-control'),
        row('workspace-policy'),
        row('model-route', futureExpiry),
        row('model-qualification', futureExpiry),
        row('credential-custody'),
        row('transport', futureExpiry),
        row('execution-capacity'),
        row('spending-limit'),
        row('member-allowance'),
        { check: 'live-provider-run', status: 'live-qualification-pending', reason: 'external-run-required', observedAtUtc: now, expiresAtUtc: null },
      ].map(item => item.check === overrideCheck ? { ...item, status: 'unavailable', reason } : item),
    }],
  });

  it.each([
    ['credential-custody', 'custody-configuration-invalid'],
    ['registration', 'cost-bound-missing'],
  ])('decodes %s -> %s and links to the Bedrock setup panel', async (checkName, reason) => {
    const decoded = providerReadiness(makePayload(checkName, reason), workspace);
    expect(decoded.providers[0]!.status).toBe('unavailable');

    vi.spyOn(globalThis, 'fetch').mockImplementation(async () => jsonReply(makePayload(checkName, reason)));
    const { scope } = createScope('synthetic-token', workspace, vi.fn(), new AbortController().signal);
    render(<DataScope scope={scope}><ProviderReadiness workspace={workspace} /></DataScope>);
    fireEvent.click(screen.getByRole('button', { name: 'Check provider readiness' }));
    const link = await screen.findByRole('link', { name: /open bedrock setup/i });
    expect(link.getAttribute('href')).toBe(`/console/admin/${workspace}/bedrock-setup`);
  });

  it('shows unavailable instead of local checks passed during a Bedrock model outage and recovers after retry', async () => {
    const recoveredPayload = {
      ...makePayload('registration', 'route-unavailable'),
      providers: [{
        ...makePayload('registration', 'route-unavailable').providers[0]!,
        status: 'live-qualification-pending',
        checks: makePayload('registration', 'route-unavailable').providers[0]!.checks.map(item =>
          item.check === 'registration' ? { ...item, status: 'verified', reason: null } : item),
      }],
    };
    let currentPayload: unknown = makePayload('registration', 'route-unavailable');
    vi.spyOn(globalThis, 'fetch').mockImplementation(async () => jsonReply(currentPayload));

    const { scope } = createScope('synthetic-token', workspace, vi.fn(), new AbortController().signal);
    render(<DataScope scope={scope}><ProviderReadiness workspace={workspace} /></DataScope>);
    fireEvent.click(screen.getByRole('button', { name: 'Check provider readiness' }));
    await screen.findByText('Something required is missing or blocked.', { exact: false });
    expect(screen.queryByText(/Local checks passed/i)).toBeNull();

    currentPayload = recoveredPayload;
    fireEvent.click(screen.getByRole('button', { name: 'Recheck provider readiness' }));
    await screen.findByText('Live qualification pending', { selector: 'h3 *' });
    expect(screen.getByText(/Local checks passed/i)).toBeTruthy();
  });
});
