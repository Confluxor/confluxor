import { useState } from 'react';
import { ApiError, digest } from '../api';
import {
  activateBedrockRenewal,
  bedrockReadinessPath,
  decodeBedrockReadiness,
  type BedrockReadinessReport,
  type BedrockRenewalResult,
  type BedrockSetupState,
} from '../bedrock-api';
import { useAction, useRead } from '../session';
import { Badge, Confirm, Feedback, Field, Heading, Panel, Table } from '../ui';

export const BEDROCK_SETUP_PANEL_ID = 'bedrock-setup';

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
  401: 'Your session expired or was rejected. Sign in again.',
  403: 'Your session does not include permission to inspect or manage Bedrock readiness.',
  404: 'This workspace is unavailable or lacks an active installation grant.',
  503: 'The server could not confirm current Bedrock readiness state. Recheck later.',
};

const refusalMessage = (error: unknown) => error instanceof ApiError ? refusals[error.status] : undefined;

const instant = (value: string) => (
  <time dateTime={value}>{new Date(value).toISOString().slice(0, 19).replace('T', ' ')} UTC</time>
);

function isExpiredAtEvaluation(report: BedrockReadinessReport): boolean {
  return report.expiresAtUtc !== null && Date.parse(report.expiresAtUtc) <= Date.parse(report.evaluatedAtUtc);
}

export function BedrockSetup({ workspace }: { workspace: string }) {
  const [opened, setOpened] = useState(false);
  const [expectedDigest, setExpectedDigest] = useState('');
  const view = useRead(
    opened ? bedrockReadinessPath(workspace) : null,
    raw => decodeBedrockReadiness(raw, workspace),
    { poll: 60_000 },
  );
  const renew = useAction<BedrockRenewalResult>(true);

  const report = view.error ? undefined : view.data?.report ?? undefined;
  const expired = report ? isExpiredAtEvaluation(report) : false;
  const trimmedDigest = expectedDigest.trim();
  const digestValid = digest(trimmedDigest);

  return (
    <div className="stack">
      <Heading
        title="AWS Bedrock setup and credential lifecycle"
        description="Guided read-only readiness checks, short-lived STS renewal, and custody verification. Read-only checks never mutate IAM policies or dispatch inference."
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
              Overall setup: <Badge value={expired ? 'Stale' : stateLabels[report.state]} />{' '}
              Session: <Badge value={expired ? 'Stale' : sessionLabels[report.sessionState]} />{' '}
              Live run: <Badge value="Live qualification pending" />
            </p>
            <dl className="facts">
              <div><dt>Verified account</dt><dd>{report.verifiedAccountId ?? 'Not recorded'}</dd></div>
              <div><dt>Verified region</dt><dd>{report.verifiedRegion ?? 'Not recorded'}</dd></div>
              <div><dt>Verified model</dt><dd>{report.verifiedModelId ?? 'Not recorded'}</dd></div>
              <div><dt>Local token/cost bound (#38)</dt><dd>{report.localAccountingVerified ? 'Verified' : 'Missing or invalid'}</dd></div>
              <div><dt>Sender/reconciler custody</dt><dd>{report.custodyVerified ? 'Verified' : 'Not verified'}</dd></div>
              <div><dt>Obsolete CountTokens config</dt><dd>{report.obsoleteCounterConfigDetected ? 'Detected (must remove)' : 'None'}</dd></div>
              <div><dt>Evaluated at</dt><dd>{instant(report.evaluatedAtUtc)}</dd></div>
              <div><dt>Last usable expiry</dt><dd>{report.expiresAtUtc ? instant(report.expiresAtUtc) : 'Not recorded (unknown)'}</dd></div>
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

      <Panel title="Atomic STS credential renewal (scoped admin action)">
        <p>
          After refreshing short-lived credentials externally via <code>aws sso login</code> or <code>aws sts assume-role</code> with MFA,
          stage <code>bedrock-sender.json</code> and activate it atomically by confirming the current configuration SHA-256.
        </p>
        <div className="filters">
          <Field
            label="Expected configuration SHA-256"
            error={trimmedDigest && !digestValid ? 'Enter exactly 64 hexadecimal characters.' : undefined}
          >
            <input
              type="text"
              value={expectedDigest}
              maxLength={64}
              autoComplete="off"
              spellCheck={false}
              disabled={renew.busy}
              onChange={event => {
                setExpectedDigest(event.target.value);
                if (renew.error || renew.result) renew.clear();
              }}
            />
          </Field>
          <Confirm
            label="Activate renewed credentials"
            disabled={!digestValid || renew.busy}
            action={() => {
              void renew.run((request, signal) => activateBedrockRenewal(request, workspace, trimmedDigest, signal));
            }}
          >
            <p>Atomically swap the staged short-lived Bedrock sender credential against configuration digest {trimmedDigest}.</p>
          </Confirm>
        </div>
        <Feedback error={renew.error} pending={renew.busy} />
        {renew.result && (
          <p className={renew.result.activated ? 'notice' : 'notice error'} role={renew.result.activated ? 'status' : 'alert'}>
            {renew.result.message ?? (renew.result.activated ? 'Bedrock sender credentials activated atomically.' : 'Credential renewal refused.')}
          </p>
        )}
      </Panel>
    </div>
  );
}
