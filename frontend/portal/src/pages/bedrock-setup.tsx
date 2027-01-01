import { useEffect, useId, useState } from 'react';
import { ApiError, digest, utcTimestamp } from '../api';
import {
  activateBedrockRenewal,
  bedrockReadinessPath,
  computeEffectiveBedrockExpiry,
  computeLastUsableBedrockExpiry,
  decodeBedrockReadiness,
  isChinaAwsRegion,
  isValidAwsAccountId,
  parseStsCredentialJson,
  preflightBedrockSelection,
  scrubBedrockSecrets,
  stageBedrockCredentials,
  type BedrockReadinessReport,
  type BedrockReadinessResponse,
  type BedrockRenewalResult,
  type BedrockSetupState,
  type BedrockStageResult,
} from '../bedrock-api';
import { useAction, useRead } from '../session';
import { Badge, Confirm, Feedback, Field, Heading, Identifier, Panel, Table } from '../ui';

export const BEDROCK_SETUP_PANEL_ID = 'bedrock-setup';

const defaultEligibleRegions = [
  'us-east-1',
  'us-west-2',
  'eu-west-1',
  'eu-west-2',
  'eu-central-1',
  'ap-northeast-1',
];

const stateLabels: Record<BedrockSetupState, string> = {
  notConfigured: 'Not configured',
  ready: 'Ready (local checks)',
  expiringSoon: 'Expiring soon',
  notReady: 'Not ready',
};

const sessionLabels: Record<BedrockReadinessReport['sessionState'], string> = {
  missing: 'Missing',
  active: 'Active',
  expiringSoon: 'Expiring soon',
  expired: 'Expired',
  revokedOrDenied: 'Revoked or denied',
};

const scopeLabels: Record<BedrockReadinessReport['guidance'][number]['scope'], string> = {
  readOnlyReadiness: 'Read-only check',
  scopedOperatorReauth: 'Scoped operator reauth',
  scopedAdminRenewal: 'Scoped admin action',
};

const refusals: Record<number, string> = {
  400: 'The server rejected the submitted Bedrock input.',
  401: 'Your session expired or was rejected. Sign in again.',
  403: 'Your session does not include permission to inspect or manage Bedrock readiness.',
  404: 'This workspace is unavailable or lacks an active installation grant.',
  409: 'The staged credential is expired or conflicts with the active Bedrock configuration.',
  503: 'The server could not confirm current Bedrock readiness state. Recheck later.',
};

const refusalMessage = (error: unknown) => error instanceof ApiError ? refusals[error.status] : undefined;

const instant = (value: string) => (
  <time dateTime={value}>{new Date(value).toISOString().slice(0, 19).replace('T', ' ')} UTC</time>
);

function isExpiredAtEvaluation(report: BedrockReadinessReport, effectiveExpiry: string | null): boolean {
  const evaluatedAt = Date.parse(report.evaluatedAtUtc);
  return (report.expiresAtUtc !== null && Date.parse(report.expiresAtUtc) <= evaluatedAt) ||
    (effectiveExpiry !== null && Date.parse(effectiveExpiry) <= evaluatedAt);
}

export function BedrockSetup({ workspace }: { workspace: string }) {
  const regionListId = useId();
  const [opened, setOpened] = useState(false);

  // Guided target selection & preflight state.
  const [accountInput, setAccountInput] = useState('');
  const [regionInput, setRegionInput] = useState('');
  const [modelInput, setModelInput] = useState('');
  const [accountEdited, setAccountEdited] = useState(false);
  const [regionEdited, setRegionEdited] = useState(false);
  const [modelEdited, setModelEdited] = useState(false);

  // Staging state (cleared immediately on submit and unmount).
  const [rawStsJson, setRawStsJson] = useState('');
  const [stsAccessKeyId, setStsAccessKeyId] = useState('');
  const [stsSecretAccessKey, setStsSecretAccessKey] = useState('');
  const [stsSessionToken, setStsSessionToken] = useState('');
  const [stsExpirationUtc, setStsExpirationUtc] = useState('');
  const [stageClientError, setStageClientError] = useState<string | null>(null);

  // Renewal activation state.
  const [expectedDigest, setExpectedDigest] = useState('');
  const [digestEdited, setDigestEdited] = useState(false);

  const view = useRead(
    opened ? bedrockReadinessPath(workspace) : null,
    raw => decodeBedrockReadiness(raw, workspace),
    { poll: 60_000 },
  );
  const preflight = useAction<BedrockReadinessResponse>(false);
  const stage = useAction<BedrockStageResult>(false);
  const renew = useAction<BedrockRenewalResult>(true);

  const clearStageSecrets = () => {
    setRawStsJson('');
    setStsAccessKeyId('');
    setStsSecretAccessKey('');
    setStsSessionToken('');
    setStsExpirationUtc('');
  };

  useEffect(() => () => {
    setRawStsJson('');
    setStsAccessKeyId('');
    setStsSecretAccessKey('');
    setStsSessionToken('');
    setStsExpirationUtc('');
  }, []);

  const report = view.error ? undefined : view.data?.report ?? undefined;
  const effectiveExpiry = report ? computeEffectiveBedrockExpiry(report) : null;
  const lastUsableExpiry = report ? computeLastUsableBedrockExpiry(report, effectiveExpiry) : null;
  const expired = report ? isExpiredAtEvaluation(report, effectiveExpiry) : false;
  const qualificationExceedsSts = !!(
    report?.stsExpiresAtUtc &&
    report.qualificationExpiresAtUtc &&
    Date.parse(report.qualificationExpiresAtUtc) > Date.parse(report.stsExpiresAtUtc)
  );

  const eligibleRegions = report?.configuredTarget?.eligibleRegions.length
    ? report.configuredTarget.eligibleRegions
    : defaultEligibleRegions;
  const eligibleModels = report?.configuredTarget?.eligibleModels ?? [];

  const resolvedAccount = accountEdited ? accountInput : (accountInput || report?.configuredTarget?.accountId || report?.verifiedAccountId || '');
  const resolvedRegion = regionEdited ? regionInput : (regionInput || report?.configuredTarget?.region || report?.verifiedRegion || eligibleRegions[0] || '');
  const resolvedModel = modelEdited ? modelInput : (modelInput || report?.configuredTarget?.modelId || report?.verifiedModelId || eligibleModels[0]?.modelId || '');

  const trimmedAccount = resolvedAccount.trim();
  const trimmedRegion = resolvedRegion.trim();
  const trimmedModel = resolvedModel.trim();

  const accountError = trimmedAccount && !isValidAwsAccountId(trimmedAccount)
    ? 'AWS account ID must be exactly 12 digits.'
    : undefined;
  const regionError = trimmedRegion && isChinaAwsRegion(trimmedRegion)
    ? 'China AWS partition regions (cn-*) are unsupported and blocked.'
    : undefined;
  const selectedModelInfo = eligibleModels.find(m => m.modelId === trimmedModel);
  const preflightCanRun = isValidAwsAccountId(trimmedAccount) && !!trimmedRegion && !isChinaAwsRegion(trimmedRegion) && !!trimmedModel && !preflight.busy;

  const hasDigestDrift = !!(
    report?.currentConfigurationSha256 &&
    report.qualifiedConfigurationSha256 &&
    report.currentConfigurationSha256.toLowerCase() !== report.qualifiedConfigurationSha256.toLowerCase()
  );

  const effectiveDigest = digestEdited
    ? expectedDigest
    : (expectedDigest || report?.currentConfigurationSha256 || '');
  const trimmedDigest = effectiveDigest.trim();
  const digestValid = digest(trimmedDigest);

  const trimmedStsKey = stsAccessKeyId.trim();
  const isStaticAkiaKey = /^AKIA/i.test(trimmedStsKey);
  const stsKeyError = isStaticAkiaKey
    ? 'Static IAM access keys (AKIA*) are prohibited. Provide short-lived STS credentials (ASIA*).'
    : (trimmedStsKey && !/^ASIA/i.test(trimmedStsKey)
      ? 'AWS access key ID must start with ASIA.'
      : undefined);
  const stsTokenError = stsSessionToken.trim().length > 4096
    ? 'AWS STS session token cannot exceed 4096 characters.'
    : undefined;
  const stsExpiryError = stsExpirationUtc.trim() && !utcTimestamp(stsExpirationUtc.trim())
    ? 'Enter a UTC ISO-8601 timestamp ending in Z or +00:00.'
    : undefined;

  const preflightReport = preflight.result?.report ?? undefined;

  const handleParseStsJson = () => {
    setStageClientError(null);
    stage.clear();
    if (!rawStsJson.trim()) {
      setStageClientError('Paste AWS STS JSON output before parsing.');
      return;
    }
    try {
      const parsed = parseStsCredentialJson(rawStsJson);
      setStsAccessKeyId(parsed.accessKeyId);
      setStsSecretAccessKey(parsed.secretAccessKey);
      setStsSessionToken(parsed.sessionToken);
      setStsExpirationUtc(parsed.expirationUtc);
      setRawStsJson('');
    } catch (error) {
      setRawStsJson('');
      setStageClientError(scrubBedrockSecrets(error instanceof Error ? error.message : 'Unable to parse STS JSON.'));
    }
  };

  const handleStageSubmit = () => {
    setStageClientError(null);
    stage.clear();

    let accessKeyId = stsAccessKeyId.trim();
    let secretAccessKey = stsSecretAccessKey.trim();
    let sessionToken = stsSessionToken.trim();
    let expirationUtc = stsExpirationUtc.trim();

    if ((!accessKeyId || !secretAccessKey || !sessionToken || !expirationUtc) && rawStsJson.trim()) {
      try {
        const parsed = parseStsCredentialJson(rawStsJson);
        accessKeyId = parsed.accessKeyId;
        secretAccessKey = parsed.secretAccessKey;
        sessionToken = parsed.sessionToken;
        expirationUtc = parsed.expirationUtc;
      } catch (error) {
        clearStageSecrets();
        setStageClientError(scrubBedrockSecrets(error instanceof Error ? error.message : 'Unable to parse STS JSON.'));
        return;
      }
    }

    if (/^AKIA/i.test(accessKeyId)) {
      clearStageSecrets();
      setStageClientError('Static IAM access keys (AKIA*) are prohibited. Provide short-lived STS credentials (ASIA*).');
      return;
    }
    if (!/^ASIA/i.test(accessKeyId) || !secretAccessKey || !sessionToken || sessionToken.length > 4096 || !utcTimestamp(expirationUtc)) {
      clearStageSecrets();
      setStageClientError('Provide valid short-lived STS credentials (ASIA*, secret key, session token <= 4096 chars, and UTC expiration).');
      return;
    }

    // Clear React state immediately before dispatching the async request.
    clearStageSecrets();
    void stage.run(async (request, signal) => {
      const result = await stageBedrockCredentials(request, workspace, {
        accessKeyId,
        secretAccessKey,
        sessionToken,
        expirationUtc,
      }, signal);
      if (result.staged && result.currentConfigurationSha256 && !digestEdited) {
        setExpectedDigest(result.currentConfigurationSha256);
      }
      if (opened) void view.refetch();
      return result;
    });
  };

  return (
    <div className="stack">
      <Heading
        title="AWS Bedrock setup and credential lifecycle"
        description="Guided read-only readiness checks, target preflight, short-lived STS staging, and atomic renewal activation. Read-only checks never mutate IAM policies or dispatch inference."
      />

      <Panel title="Non-AWS independence and verification boundary">
        <p>
          AWS Bedrock is optional. Local-first and non-AWS providers remain unaffected when Bedrock is unconfigured or unavailable.
        </p>
        <p>
          STS and model-access checks verify local configuration only and never replace a live provider run.
          External providers remain <Badge value="Live qualification pending" /> until a separately authorized live run is recorded.
        </p>
      </Panel>

      <Panel
        title="Read-only readiness check"
        actions={(
          <button
            type="button"
            disabled={opened && view.isFetching}
            onClick={() => opened ? void view.refetch() : setOpened(true)}
          >
            {opened ? 'Recheck Bedrock readiness' : 'Check Bedrock readiness'}
          </button>
        )}
      >
        <p>This check is strictly read-only. It never requests static IAM secret keys, mutates IAM, or submits tasks.</p>
        {opened && (refusalMessage(view.error)
          ? <p className="notice error" role="alert">{refusalMessage(view.error)}</p>
          : <Feedback error={view.error} pending={view.isPending} />)}

        {report && (
          <div className="stack">
            <p>
              Overall setup: <Badge value={expired ? 'Stale' : qualificationExceedsSts ? stateLabels.notReady : stateLabels[report.state]} />{' '}
              Session: <Badge value={expired ? 'Stale' : sessionLabels[report.sessionState]} />{' '}
              Live run: <Badge value="Live qualification pending" />
            </p>

            {hasDigestDrift && (
              <p className="notice error" role="alert">
                Configuration digest drift detected: active configuration SHA-256 differs from the pinned qualified gateway configuration SHA-256.
              </p>
            )}

            <dl className="facts">
              <div><dt>Verified account</dt><dd>{report.verifiedAccountId ?? 'Not recorded'}</dd></div>
              <div><dt>Verified region</dt><dd>{report.verifiedRegion ?? 'Not recorded'}</dd></div>
              <div><dt>Verified model</dt><dd>{report.verifiedModelId ?? 'Not recorded'}</dd></div>
              <div><dt>Local token/cost bound (#38)</dt><dd>{report.localAccountingVerified ? 'Verified' : 'Missing or invalid'}</dd></div>
              <div><dt>Sender/reconciler custody</dt><dd>{report.custodyVerified ? 'Verified' : 'Not verified'}</dd></div>
              <div><dt>Obsolete CountTokens config</dt><dd>{report.obsoleteCounterConfigDetected ? 'Detected (must remove)' : 'None'}</dd></div>
              <div><dt>Current configuration SHA-256</dt><dd>{report.currentConfigurationSha256 ? <Identifier value={report.currentConfigurationSha256} /> : 'Not recorded'}</dd></div>
              <div><dt>Qualified configuration SHA-256</dt><dd>{report.qualifiedConfigurationSha256 ? <Identifier value={report.qualifiedConfigurationSha256} /> : 'Not recorded'}</dd></div>
              <div><dt>Staged renewal status</dt><dd>{report.stagedRenewal?.present
                ? (report.stagedRenewal.valid && report.stagedRenewal.expiresAtUtc
                  ? <>Valid — expires {instant(report.stagedRenewal.expiresAtUtc)}</>
                  : `Invalid (${report.stagedRenewal.message ?? report.stagedRenewal.failureCode})`)
                : 'Not staged'}</dd></div>
              <div><dt>Evaluated at</dt><dd>{instant(report.evaluatedAtUtc)}</dd></div>
              <div><dt>Effective expiry</dt><dd>{effectiveExpiry ? instant(effectiveExpiry) : 'Not recorded (unknown)'}</dd></div>
              <div><dt>Last usable expiry</dt><dd>{lastUsableExpiry ? instant(lastUsableExpiry) : 'Not recorded'}</dd></div>
              <div><dt>Remaining session TTL</dt><dd>{report.remainingSessionTtl ?? 'Not recorded'}</dd></div>
            </dl>

            {report.findings.length > 0 && (
              <Table
                caption="Bedrock readiness findings"
                data={report.findings.map(f => ({
                  code: f.code,
                  component: f.component,
                  message: f.message,
                }))}
                columns={[
                  { key: 'code', title: 'Code' },
                  { key: 'component', title: 'Component' },
                  { key: 'message', title: 'Details' },
                ]}
              />
            )}

            {report.guidance.length > 0 && (
              <Table
                caption="Action guidance (read-only vs scoped admin)"
                data={report.guidance.map(g => ({
                  scope: scopeLabels[g.scope],
                  summary: g.summary,
                  flow: g.officialAwsFlow,
                  mfa: g.requiresMfaOrReauth ? 'Required' : 'Not required',
                  iam: g.mutatesAwsIam ? 'Mutates IAM' : 'No IAM mutation',
                }))}
                columns={[
                  { key: 'scope', title: 'Scope' },
                  { key: 'summary', title: 'Summary' },
                  { key: 'flow', title: 'Official AWS flow' },
                  { key: 'mfa', title: 'MFA / reauth' },
                  { key: 'iam', title: 'IAM impact' },
                ]}
              />
            )}
          </div>
        )}
      </Panel>

      <Panel title="Guided target selection and read-only preflight">
        <p>
          Select a target 12-digit AWS account, commercial region (<code>cn-*</code> blocked), and Bedrock model with #38 local token accounting before enabling dispatch.
          Preflight is read-only and never modifies active readiness snapshots.
        </p>
        <div className="filters">
          <Field label="AWS account ID (12 digits)" error={accountError} force={!!accountError}>
            <input
              type="text"
              value={resolvedAccount}
              maxLength={12}
              autoComplete="off"
              spellCheck={false}
              disabled={preflight.busy}
              onChange={event => {
                setAccountEdited(true);
                setAccountInput(event.target.value);
                if (preflight.error || preflight.result) preflight.clear();
              }}
            />
          </Field>
          <Field label="AWS region" error={regionError} force={!!regionError}>
            <input
              type="text"
              list={regionListId}
              value={resolvedRegion}
              autoComplete="off"
              spellCheck={false}
              disabled={preflight.busy}
              onChange={event => {
                setRegionEdited(true);
                setRegionInput(event.target.value);
                if (preflight.error || preflight.result) preflight.clear();
              }}
            />
          </Field>
          <datalist id={regionListId}>
            {eligibleRegions.map(region => (
              <option key={region} value={region} />
            ))}
          </datalist>
          <Field label="Bedrock model">
            <select
              value={resolvedModel}
              disabled={preflight.busy}
              onChange={event => {
                setModelEdited(true);
                setModelInput(event.target.value);
                if (preflight.error || preflight.result) preflight.clear();
              }}
            >
              {eligibleModels.length === 0 && (
                <option value={resolvedModel}>
                  {resolvedModel || 'Select a model after checking readiness'}
                </option>
              )}
              {eligibleModels.map(model => (
                <option key={`${model.region}:${model.modelId}`} value={model.modelId}>
                  {model.modelId} ({model.region}) — {model.localAccountingVerified ? '#38 verified' : '#38 missing'}
                </option>
              ))}
            </select>
          </Field>
          <button
            type="button"
            disabled={!preflightCanRun}
            onClick={() => {
              void preflight.run((request, signal) => preflightBedrockSelection(
                request,
                workspace,
                { accountId: trimmedAccount, region: trimmedRegion, modelId: trimmedModel },
                signal,
              ));
            }}
          >
            Run read-only preflight check
          </button>
        </div>
        {selectedModelInfo && (
          <p className="meta">
            Local token accounting (#38):{' '}
            <Badge value={selectedModelInfo.localAccountingVerified ? 'Verified' : 'Unavailable'} />{' '}
            {selectedModelInfo.localAccountingMechanism}
          </p>
        )}
        <Feedback error={preflight.error} pending={preflight.busy} />
        {preflightReport && (
          <div className="stack">
            <p>
              Preflight result: <Badge value={stateLabels[preflightReport.state]} />{' '}
              Local accounting (#38): <Badge value={preflightReport.localAccountingVerified ? 'Verified' : 'Unavailable'} />{' '}
              Live run: <Badge value="Live qualification pending" />
            </p>
            {preflightReport.findings.length > 0 && (
              <Table
                caption="Preflight findings"
                data={preflightReport.findings.map(f => ({
                  code: f.code,
                  component: f.component,
                  message: f.message,
                }))}
                columns={[
                  { key: 'code', title: 'Code' },
                  { key: 'component', title: 'Component' },
                  { key: 'message', title: 'Details' },
                ]}
              />
            )}
          </div>
        )}
      </Panel>

      <Panel title="Atomic STS credential renewal (scoped admin action)">
        <p>
          <strong>Step 1 — Stage short-lived STS credentials:</strong> Refresh credentials externally via <code>aws sso login</code> or <code>aws sts assume-role</code> with MFA,
          paste the JSON output or enter individual temporary fields below. Static <code>AKIA*</code> keys are blocked. Secret inputs are cleared immediately on submit or unmount.
        </p>
        <div className="stack">
          <Field label="Paste AWS STS JSON output">
            <textarea
              value={rawStsJson}
              rows={3}
              autoComplete="off"
              spellCheck={false}
              disabled={stage.busy}
              onChange={event => {
                setRawStsJson(event.target.value);
                if (stageClientError) setStageClientError(null);
              }}
            />
          </Field>
          <div className="actions">
            <button type="button" disabled={stage.busy || !rawStsJson.trim()} onClick={handleParseStsJson}>
              Parse STS JSON
            </button>
          </div>
          <div className="filters">
            <Field label="STS Access Key ID (ASIA*)" error={stsKeyError} force={!!stsKeyError}>
              <input
                type="password"
                value={stsAccessKeyId}
                maxLength={128}
                autoComplete="off"
                spellCheck={false}
                disabled={stage.busy}
                onChange={event => {
                  setStsAccessKeyId(event.target.value);
                  if (stageClientError) setStageClientError(null);
                }}
              />
            </Field>
            <Field label="STS Secret Access Key">
              <input
                type="password"
                value={stsSecretAccessKey}
                maxLength={256}
                autoComplete="off"
                spellCheck={false}
                disabled={stage.busy}
                onChange={event => {
                  setStsSecretAccessKey(event.target.value);
                  if (stageClientError) setStageClientError(null);
                }}
              />
            </Field>
            <Field label="STS Session Token" error={stsTokenError} force={!!stsTokenError}>
              <input
                type="password"
                value={stsSessionToken}
                maxLength={4097}
                autoComplete="off"
                spellCheck={false}
                disabled={stage.busy}
                onChange={event => {
                  setStsSessionToken(event.target.value);
                  if (stageClientError) setStageClientError(null);
                }}
              />
            </Field>
            <Field label="STS Expiration (UTC ISO-8601)" error={stsExpiryError} force={!!stsExpiryError}>
              <input
                type="text"
                value={stsExpirationUtc}
                placeholder="2026-12-31T14:00:00Z"
                autoComplete="off"
                spellCheck={false}
                disabled={stage.busy}
                onChange={event => {
                  setStsExpirationUtc(event.target.value);
                  if (stageClientError) setStageClientError(null);
                }}
              />
            </Field>
            <button
              type="button"
              disabled={stage.busy || isStaticAkiaKey}
              onClick={handleStageSubmit}
            >
              Stage short-lived STS credentials
            </button>
          </div>
          {stageClientError && <p className="notice error" role="alert">{scrubBedrockSecrets(stageClientError)}</p>}
          {refusalMessage(stage.error)
            ? <p className="notice error" role="alert">{refusalMessage(stage.error)}</p>
            : <Feedback error={stage.error} pending={stage.busy} />}
          {stage.result && (
            <p className={stage.result.staged ? 'notice' : 'notice error'} role={stage.result.staged ? 'status' : 'alert'}>
              {scrubBedrockSecrets(stage.result.message ?? (stage.result.staged ? 'Short-lived Bedrock STS credential staged atomically.' : 'Credential staging refused.'))}
              {stage.result.stagedExpirationUtc && <> Expires {instant(stage.result.stagedExpirationUtc)}.</>}
            </p>
          )}
        </div>

        <p>
          <strong>Step 2 — Activate renewed credentials:</strong> Confirm the active configuration SHA-256 to atomically swap the staged credential.
        </p>
        <div className="filters">
          <Field
            label="Expected configuration SHA-256"
            error={trimmedDigest && !digestValid ? 'Enter exactly 64 hexadecimal characters.' : undefined}
          >
            <input
              type="text"
              value={effectiveDigest}
              maxLength={64}
              autoComplete="off"
              spellCheck={false}
              disabled={renew.busy}
              onChange={event => {
                setDigestEdited(true);
                setExpectedDigest(event.target.value);
                if (renew.error || renew.result) renew.clear();
              }}
            />
          </Field>
          {report?.currentConfigurationSha256 && (
            <button
              type="button"
              disabled={renew.busy}
              onClick={() => {
                setDigestEdited(true);
                setExpectedDigest(report.currentConfigurationSha256!);
                if (renew.error || renew.result) renew.clear();
              }}
            >
              Use current configuration SHA-256
            </button>
          )}
          <Confirm
            label="Activate renewed credentials"
            disabled={!digestValid || renew.busy}
            action={() => {
              void renew.run(async (request, signal) => {
                const result = await activateBedrockRenewal(request, workspace, trimmedDigest, signal);
                if (result.activated) {
                  setExpectedDigest('');
                  setDigestEdited(false);
                  if (opened) void view.refetch();
                }
                return result;
              });
            }}
          >
            <p>Atomically swap the staged short-lived Bedrock sender credential against configuration digest {trimmedDigest}.</p>
          </Confirm>
        </div>
        <Feedback error={renew.error} pending={renew.busy} />
        {renew.result && (
          <div className={renew.result.activated ? 'notice' : 'notice error'} role={renew.result.activated ? 'status' : 'alert'}>
            <p>{renew.result.message ?? (renew.result.activated ? 'Bedrock sender credentials activated atomically.' : 'Credential renewal refused.')}</p>
            {renew.result.nextConfigurationSha256 && (
              <p>Next configuration SHA-256: <Identifier value={renew.result.nextConfigurationSha256} /></p>
            )}
            {renew.result.newExpirationUtc && (
              <p>New expiration: {instant(renew.result.newExpirationUtc)}</p>
            )}
          </div>
        )}
      </Panel>
    </div>
  );
}
