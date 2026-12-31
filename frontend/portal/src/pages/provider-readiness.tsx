import { useState } from 'react';
import { accessDenied, ApiError, id, record, rows, sameId, utcTimestamp } from '../api';
import { Link } from '../app';
import { href } from '../routes';
import { useRead } from '../session';
import { Badge, Feedback, Panel, Table } from '../ui';

const invalid = () => new ApiError(0, 'Provider readiness could not be verified.');
const statuses = {
  verified: 'Verified', configured: 'Configured, not verified', stale: 'Stale', unavailable: 'Unavailable',
  'live-qualification-pending': 'Live qualification pending', 'not-required': 'Not required',
};
type Status = keyof typeof statuses;
type Target = 'installation' | 'workspace' | 'finance' | 'bedrock' | 'none';
type Finding = { status: Status; problem: string; remedy: string; target: Target };
const finding = (status: Status, target: Target, problem: string, remedy: string): Finding => ({ status, target, problem, remedy });

const expired = finding('stale', 'installation', 'The route evidence expired.', 'Renew the route evidence, then recheck.');
// Every reason the server can give, by check. An unlisted pair is refused rather than shown as ready.
const checks: Record<string, { title: string; reasons: Record<string, Finding> }> = {
  registration: { title: 'Installed route', reasons: {
    'route-unavailable': finding('unavailable', 'installation', 'The provider route is not available.', 'Review the installed provider configuration.'),
    'cost-bound-missing': finding('unavailable', 'bedrock', 'A required local input/cost bound is missing.', 'Configure the local bound per #38 in Bedrock setup.') } },
  'dispatch-control': { title: 'Dispatch controls', reasons: {
    'dispatch-stopped': finding('unavailable', 'installation', 'Dispatch is stopped for this installation.', 'Review the installation stop controls.'),
    'provider-stopped': finding('unavailable', 'installation', 'This provider is stopped.', 'Review the installation stop controls.') } },
  'workspace-policy': { title: 'Workspace eligibility', reasons: {
    'restricted-by-workspace': finding('unavailable', 'workspace', 'This workspace does not allow the provider.', 'Review Delegated provider eligibility.'),
    'funding-restricted': finding('unavailable', 'workspace', 'The workspace routing limit excludes this funding source.', 'Review the workspace routing limit.'),
    'model-restricted': finding('unavailable', 'workspace', 'The workspace routing limit excludes this model revision.', 'Review the workspace routing limit.') } },
  'model-route': { title: 'Model and endpoint', reasons: {
    'model-not-configured': finding('unavailable', 'installation', 'No model is configured.', 'Configure a model for this provider.'),
    'route-not-qualified': finding('unavailable', 'installation', 'The model and endpoint have no current qualified route.', 'Install a qualified route for this model and region.'),
    'route-expired': expired } },
  'model-qualification': { title: 'Model qualification', reasons: {
    'qualification-missing': finding('unavailable', 'installation', 'No current model qualification exists.', 'Complete the required model qualification.'),
    'qualification-expired': finding('stale', 'installation', 'The model qualification expired.', 'Renew the qualification, then recheck.') } },
  'credential-custody': { title: 'Credential custody', reasons: {
    'credential-not-enrolled': finding('unavailable', 'installation', 'No credential is enrolled.', 'Enroll a credential for this provider.'),
    'credential-withdrawn': finding('unavailable', 'installation', 'The approval of the enrolled credential was withdrawn.', 'Activate a current credential.'),
    'custody-check-failed': finding('unavailable', 'installation', 'The stored credential failed its custody check.', 'Enroll the credential again.'),
    'credential-expired': finding('stale', 'installation', 'The credential expired.', 'Sign in again or renew the credential, then recheck.'),
    'custody-not-verified': finding('configured', 'installation', 'A credential is selected. Its custody is not verified.', 'Verify custody with the required installation access.'),
    'custody-configuration-invalid': finding('unavailable', 'bedrock', 'Custody configuration is invalid or retains obsolete counter-role settings.', 'Review custody separation and remove obsolete CountTokens settings in Bedrock setup.') } },
  transport: { title: 'Verified TLS', reasons: {
    'transport-not-verified': finding('unavailable', 'installation', 'No current TLS evidence exists for the endpoint.', 'Install a route with verified TLS evidence.'),
    'route-expired': expired } },
  'execution-capacity': { title: 'Execution capacity', reasons: {
    'installation-capacity-missing': finding('unavailable', 'installation', 'The execution slots or output token limit are missing.', 'Configure the installation execution capacity.'),
    'capacity-exhausted': finding('unavailable', 'installation', 'The output token limit has no available amount.', 'Review the installation execution capacity.') } },
  'spending-limit': { title: 'Spending limits', reasons: {
    'installation-spending-limit-missing': finding('unavailable', 'installation', 'The installation or provider has no current spending limit.', 'Configure both installation spending limits.'),
    'workspace-spending-limit-missing': finding('unavailable', 'finance', 'This workspace has no spending limit.', 'Ask an installation administrator to allocate workspace funding.'),
    'spending-limit-exhausted': finding('unavailable', 'finance', 'A spending limit has no available amount.', 'Review the spending limits and reservations.'),
    'funding-not-declared': finding('unavailable', 'installation', 'The provider does not declare its funding.', 'Declare the provider funding source.') } },
  'member-allowance': { title: 'Your allowance', reasons: {
    'allowance-not-recorded': finding('unavailable', 'finance', 'No allowance is recorded for you.', 'Record a member allowance.'),
    'allowance-exhausted': finding('unavailable', 'finance', 'Your allowance has no available amount.', 'Increase the member allowance.'),
    'funding-not-declared': finding('unavailable', 'installation', 'The provider does not declare its funding.', 'Declare the provider funding source.') } },
  'live-provider-run': { title: 'Live provider run', reasons: {
    'external-run-required': finding('live-qualification-pending', 'none', 'No live run is recorded. It contacts the provider and can cost money.', 'It needs separate authorization. This page never starts it.') } },
};
const names = Object.keys(checks);
const evidenced = new Set(['model-route', 'model-qualification', 'transport']);
const optional = new Set([...evidenced, 'credential-custody', 'spending-limit', 'live-provider-run']);
// A provider inside the Worker has none of these. An external provider has all of them.
const external = ['credential-custody', 'transport', 'live-provider-run'];
const fundingLabels: Record<string, string> = { Unknown: 'Not declared', Subscription: 'Subscription',
  PrepaidMonetaryCredit: 'Prepaid credit', MeteredMonetary: 'Metered', Local: 'Local' };
const identifier = /^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/;

function exact(raw: unknown, ...fields: string[]) {
  const row = record(raw);
  if (Object.keys(row).length !== fields.length || fields.some(field => !Object.hasOwn(row, field))) throw invalid();
  return row;
}
type Check = { name: string; status: Status; finding?: Finding; observedAtUtc: string; expiresAtUtc: string | null };

function readCheck(raw: unknown, name: string, now: string): Check {
  const { check, status, reason, observedAtUtc, expiresAtUtc } = exact(raw, 'check', 'status', 'reason', 'observedAtUtc', 'expiresAtUtc');
  const reasons = checks[name]!.reasons;
  const found = typeof reason === 'string' && Object.hasOwn(reasons, reason) ? reasons[reason] : undefined;
  if (check !== name || !utcTimestamp(observedAtUtc) || (reason === null ? status !== 'verified' && !(status === 'not-required' && optional.has(name) && expiresAtUtc === null) || name === 'live-provider-run' && status === 'verified' : !found || status !== found.status) ||
    (expiresAtUtc !== null && (!utcTimestamp(expiresAtUtc) || !evidenced.has(name) && name !== 'credential-custody')) ||
    status === 'verified' && (expiresAtUtc === null ? evidenced.has(name) : Date.parse(expiresAtUtc) <= Date.parse(now)) ||
    status === 'stale' && (expiresAtUtc === null || Date.parse(expiresAtUtc) > Date.parse(now))) throw invalid();
  return { name, status: status as Status, finding: found, observedAtUtc, expiresAtUtc };
}

export function providerReadiness(raw: unknown, workspace: string) {
  const { version, workspace: subject, observedAtUtc, installation, providers: entries } =
    exact(raw, 'version', 'workspace', 'observedAtUtc', 'installation', 'providers');
  if (version !== 1 || !sameId(subject, workspace) || !utcTimestamp(observedAtUtc) || !Array.isArray(entries) || entries.length > 64) throw invalid();
  const [installed, ...rest] = rows(installation);
  const summary = exact(installed, 'check', 'status', 'reason', 'observedAtUtc', 'expiresAtUtc');
  if (rest.length || summary.check !== 'providers-installed' || !utcTimestamp(summary.observedAtUtc) || summary.expiresAtUtc !== null ||
    summary.status !== (entries.length ? 'configured' : 'unavailable') ||
    summary.reason !== (entries.length ? null : 'no-provider-installed')) throw invalid();
  const providers = entries.map(entry => {
    const { provider, model, funding, status, checks: raws } = exact(entry, 'provider', 'model', 'funding', 'status', 'checks');
    if (typeof provider !== 'string' || !identifier.test(provider) || (model !== null && (typeof model !== 'string' || !model || model.length > 256)) ||
      typeof funding !== 'string' || !Object.hasOwn(fundingLabels, funding) || !Array.isArray(raws) || raws.length !== names.length) throw invalid();
    const results = names.map((name, index) => readCheck(raws[index], name, observedAtUtc));
    if (new Set(external.map(name => results.find(item => item.name === name)!.status === 'not-required')).size !== 1) throw invalid();
    // The page repeats the server's rule, so a provider cannot appear better than its own checks.
    const expected: Status = (['unavailable', 'stale', 'configured', 'live-qualification-pending'] as const)
      .find(value => results.some(item => item.status === value)) ?? 'verified';
    if (status !== expected) throw invalid();
    return { provider, model, funding, status: expected, checks: results };
  });
  if (new Set(providers.map(item => item.provider)).size !== providers.length) throw invalid();
  return { observedAtUtc, providers };
}
type Provider = ReturnType<typeof providerReadiness>['providers'][number];

const path = (workspace: string) => '/api/v1/configuration/workspaces/' + id(workspace) + '/providers/readiness';
const noProvider = 'No provider is installed. Ask an installation administrator to install one.';
const summaries: Record<string, string> = {
  unavailable: 'Something required is missing or blocked.', stale: 'Some evidence expired.',
  configured: 'Settings exist, but some are not verified.',
  'live-qualification-pending': 'Local checks passed. No live provider run is recorded.',
  verified: 'Local checks passed. This provider runs inside the server and does not prove that a live provider works.',
};
const refusals: Record<number, string> = {
  403: 'Your session does not include provider access. Ask an installation administrator for it, then sign in again.',
  404: 'You need an active administrator role in this workspace and the installation grant to manage its providers. Ask an installation administrator to check both.',
  503: 'The server could not confirm the current installation state. Recheck. If this continues, ask an installation administrator to check the server.',
};
const refusal = (error: unknown) => error instanceof ApiError ? refusals[error.status] : undefined;

const whole = { whiteSpace: 'nowrap' } as const;
const instant = (value: string) => <time dateTime={value} style={whole}>{new Date(value).toISOString().slice(0, 16).replace('T', ' ')} UTC</time>;

function ReadinessChecks({ item, workspace }: { item: Provider; workspace: string }) {
  const targets: Record<Exclude<Target, 'none'>, [string, string]> = {
    installation: ['Open installation administration', href('admin')],
    workspace: ['Open workspace overview', href('admin', workspace)],
    finance: ['Open budgets and usage', href('admin', workspace, 'finance')],
    bedrock: ['Open Bedrock setup', href('admin', workspace, 'bedrock-setup')],
  };
  const results = new Map(item.checks.map(check => [check.name, check]));
  return <section className="stack" style={{ marginTop: 24 }} aria-label={'Readiness of ' + item.provider}>
    <h3>{item.provider} <Badge value={statuses[item.status]}/></h3>
    <p>{summaries[item.status]} Model: {item.model ?? 'not configured'}. Funding: {fundingLabels[item.funding]}.</p>
    <Table caption={'Readiness checks for ' + item.provider} data={item.checks.map(check => ({ name: check.name }))} columns={[
      { key: 'check', title: 'Check', render: row => <span style={whole}>{checks[String(row.name)]?.title}</span> },
      { key: 'status', title: 'Status', render: row => <span style={whole}><Badge value={statuses[results.get(String(row.name))!.status]}/></span> },
      { key: 'finding', title: 'What to do', render: row => {
        const found = results.get(String(row.name))?.finding;
        if (!found) return 'No action needed.';
        if (found.target === 'none') return <>{found.problem} {found.remedy}</>;
        const [title, target] = targets[found.target];
        return <>{found.problem} {found.remedy} <Link to={target}>{title}</Link></>;
      } },
      { key: 'observed', title: 'Evidence from', render: row => instant(results.get(String(row.name))!.observedAtUtc) },
      { key: 'expires', title: 'Expires', render: row => {
        const expiry = results.get(String(row.name))?.expiresAtUtc;
        return expiry ? instant(expiry) : <span style={whole}>Not recorded</span>;
      } },
    ]}/>
  </section>;
}

export function ProviderReadiness({ workspace }: { workspace: string }) {
  const [opened, setOpened] = useState(false);
  const view = useRead(opened ? path(workspace) : null, value => providerReadiness(value, workspace), { poll: 60_000 });
  const data = view.error ? undefined : view.data;
  return <Panel title="Provider readiness" actions={<button type="button" disabled={opened && view.isFetching}
    onClick={() => opened ? void view.refetch() : setOpened(true)}>{opened ? 'Recheck provider readiness' : 'Check provider readiness'}</button>}>
    <p>These checks read stored evidence. They do not contact a provider or spend funds.</p>
    {opened && (refusal(view.error) ? <p role="alert">{refusal(view.error)}</p>
      : <Feedback error={view.error} pending={view.isPending} empty={data?.providers.length === 0 ? noProvider : undefined}/>)}
    {data && <><p>Checked at {instant(data.observedAtUtc)}.</p>
      {data.providers.map(item => <ReadinessChecks key={item.provider} item={item} workspace={workspace}/>)}</>}
  </Panel>;
}

export function ProviderReadinessNotice({ workspace }: { workspace: string }) {
  const [opened, setOpened] = useState(false);
  const view = useRead(opened ? path(workspace) : null, value => providerReadiness(value, workspace));
  const denied = accessDenied(view.error);
  const data = view.error ? undefined : view.data;
  return <section className="stack" style={{ margin: '12px 0' }} aria-label="Provider readiness before submission">
    <button type="button" disabled={opened && view.isFetching} onClick={() => opened ? void view.refetch() : setOpened(true)}>
      {opened ? 'Recheck providers' : 'Check providers before submitting'}</button>
    {opened && (denied
      ? <p role="status">Only a workspace administrator with provider access can view these checks. You can still submit. If the server refuses the task, contact your workspace administrator.</p>
      : <Feedback error={view.error} pending={view.isPending} empty={data?.providers.length === 0 ? noProvider : undefined}/>)}
    {!!data?.providers.length && <><ul>{data.providers.map(item =>
      <li key={item.provider}>{item.provider}: <Badge value={statuses[item.status]}/> {summaries[item.status]}</li>)}</ul>
      <p>This is advice only. The server checks every submission again. <Link to={href('admin', workspace)}>Open readiness details</Link></p></>}
  </section>;
}
