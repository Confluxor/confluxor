import { ApiError, digest, id, record, type Request, sameId, utcTimestamp } from './api';

export type BedrockSetupState = 'notConfigured' | 'ready' | 'expiringSoon' | 'notReady';
export type BedrockSessionState = 'missing' | 'active' | 'expiringSoon' | 'expired' | 'revokedOrDenied';
export type BedrockActionScope = 'readOnlyReadiness' | 'scopedOperatorReauth' | 'scopedAdminRenewal';
export type BedrockReadinessFailureCode =
  | 'none'
  | 'accountMismatch'
  | 'regionMismatch'
  | 'unsupportedRegionPartition'
  | 'unsupportedModel'
  | 'missingLocalAccountingBound'
  | 'missingCostBound'
  | 'obsoleteCountTokensConfiguration'
  | 'senderRoleMissingOrDenied'
  | 'reconcilerCustodyInvalid'
  | 'reconcilerKeySharesPermitAuthority'
  | 'custodyTrustSeparationInvalid'
  | 'unsafeCustodyPermissions'
  | 'sessionExpired'
  | 'sessionRevokedOrDenied'
  | 'upstreamVerificationUnavailable';

export type BedrockActionGuidance = {
  scope: BedrockActionScope;
  summary: string;
  officialAwsFlow: string;
  requiresMfaOrReauth: boolean;
  mutatesAwsIam: boolean;
};

export type BedrockReadinessFinding = {
  code: BedrockReadinessFailureCode;
  component: string;
  message: string;
  guidance: BedrockActionGuidance | null;
};

export type BedrockReadinessReport = {
  state: BedrockSetupState;
  sessionState: BedrockSessionState;
  verifiedAccountId: string | null;
  verifiedRegion: string | null;
  verifiedModelId: string | null;
  remainingSessionTtl: string | null;
  localAccountingVerified: boolean;
  custodyVerified: boolean;
  obsoleteCounterConfigDetected: boolean;
  nonAwsProvidersUnaffected: boolean;
  findings: BedrockReadinessFinding[];
  guidance: BedrockActionGuidance[];
  evaluatedAtUtc: string;
  expiresAtUtc: string | null;
};

export type BedrockReadinessResponse = {
  status: number;
  workspaceId: string;
  report: BedrockReadinessReport | null;
  denialReason: string | null;
};

export type BedrockRenewalResult = {
  activated: boolean;
  nextConfigurationSha256: string | null;
  newExpirationUtc: string | null;
  failureCode: BedrockReadinessFailureCode;
  message: string | null;
};

const setupStates = new Set<string>(['notConfigured', 'ready', 'expiringSoon', 'notReady']);
const sessionStates = new Set<string>(['missing', 'active', 'expiringSoon', 'expired', 'revokedOrDenied']);
const actionScopes = new Set<string>(['readOnlyReadiness', 'scopedOperatorReauth', 'scopedAdminRenewal']);
const failureCodes = new Set<string>([
  'none', 'accountMismatch', 'regionMismatch', 'unsupportedRegionPartition', 'unsupportedModel',
  'missingLocalAccountingBound', 'missingCostBound', 'obsoleteCountTokensConfiguration',
  'senderRoleMissingOrDenied', 'reconcilerCustodyInvalid', 'reconcilerKeySharesPermitAuthority',
  'custodyTrustSeparationInvalid', 'unsafeCustodyPermissions', 'sessionExpired',
  'sessionRevokedOrDenied', 'upstreamVerificationUnavailable',
]);

const invalid = () => new ApiError(0, 'Bedrock readiness response could not be verified.');

const awsKeyPattern = /\b(?:AKIA|ASIA)[A-Z0-9_]{12,}\b/g;
const awsSessionPattern = /FwoGZXIvYXdz[A-Za-z0-9/+=_-]+/g;

export function scrubBedrockSecrets(text: string): string {
  return text.replace(awsKeyPattern, '[REDACTED]').replace(awsSessionPattern, '[REDACTED]');
}

function exact(raw: unknown, ...fields: string[]) {
  const row = record(raw);
  if (Object.keys(row).length !== fields.length || fields.some(field => !Object.hasOwn(row, field))) {
    throw invalid();
  }
  return row;
}

function nullableString(value: unknown): string | null {
  if (value === null) return null;
  if (typeof value !== 'string') throw invalid();
  return scrubBedrockSecrets(value);
}

function nullableTimestamp(value: unknown): string | null {
  if (value === null) return null;
  if (!utcTimestamp(value)) throw invalid();
  return value;
}

function decodeGuidance(raw: unknown): BedrockActionGuidance {
  const row = exact(raw, 'scope', 'summary', 'officialAwsFlow', 'requiresMfaOrReauth', 'mutatesAwsIam');
  if (typeof row.scope !== 'string' || !actionScopes.has(row.scope) ||
      typeof row.summary !== 'string' || typeof row.officialAwsFlow !== 'string' ||
      typeof row.requiresMfaOrReauth !== 'boolean' || typeof row.mutatesAwsIam !== 'boolean') {
    throw invalid();
  }
  return {
    scope: row.scope as BedrockActionScope,
    summary: scrubBedrockSecrets(row.summary),
    officialAwsFlow: scrubBedrockSecrets(row.officialAwsFlow),
    requiresMfaOrReauth: row.requiresMfaOrReauth,
    mutatesAwsIam: row.mutatesAwsIam,
  };
}

function decodeFinding(raw: unknown): BedrockReadinessFinding {
  const row = exact(raw, 'code', 'component', 'message', 'guidance');
  if (typeof row.code !== 'string' || !failureCodes.has(row.code) ||
      typeof row.component !== 'string' || typeof row.message !== 'string') {
    throw invalid();
  }
  return {
    code: row.code as BedrockReadinessFailureCode,
    component: scrubBedrockSecrets(row.component),
    message: scrubBedrockSecrets(row.message),
    guidance: row.guidance === null ? null : decodeGuidance(row.guidance),
  };
}

export const bedrockReadinessPath = (workspace: string): string =>
  '/api/v1/configuration/workspaces/' + id(workspace) + '/providers/bedrock/readiness';

export const bedrockRenewPath = (workspace: string): string =>
  '/api/v1/configuration/workspaces/' + id(workspace) + '/providers/bedrock/renew';

export function decodeBedrockReadiness(raw: unknown, workspace: string): BedrockReadinessResponse {
  const row = exact(raw, 'status', 'workspaceId', 'report', 'denialReason');
  if (typeof row.status !== 'number' || !sameId(row.workspaceId, workspace)) throw invalid();
  const denialReason = nullableString(row.denialReason);
  if (row.report === null) {
    return { status: row.status, workspaceId: workspace, report: null, denialReason };
  }
  const rep = exact(
    row.report,
    'state', 'sessionState', 'verifiedAccountId', 'verifiedRegion', 'verifiedModelId',
    'remainingSessionTtl', 'localAccountingVerified', 'custodyVerified',
    'obsoleteCounterConfigDetected', 'nonAwsProvidersUnaffected',
    'findings', 'guidance', 'evaluatedAtUtc', 'expiresAtUtc',
  );
  if (typeof rep.state !== 'string' || !setupStates.has(rep.state) ||
      typeof rep.sessionState !== 'string' || !sessionStates.has(rep.sessionState) ||
      typeof rep.localAccountingVerified !== 'boolean' ||
      typeof rep.custodyVerified !== 'boolean' ||
      typeof rep.obsoleteCounterConfigDetected !== 'boolean' ||
      typeof rep.nonAwsProvidersUnaffected !== 'boolean' ||
      !Array.isArray(rep.findings) || !Array.isArray(rep.guidance) ||
      !utcTimestamp(rep.evaluatedAtUtc)) {
    throw invalid();
  }
  return {
    status: row.status,
    workspaceId: workspace,
    denialReason,
    report: {
      state: rep.state as BedrockSetupState,
      sessionState: rep.sessionState as BedrockSessionState,
      verifiedAccountId: nullableString(rep.verifiedAccountId),
      verifiedRegion: nullableString(rep.verifiedRegion),
      verifiedModelId: nullableString(rep.verifiedModelId),
      remainingSessionTtl: nullableString(rep.remainingSessionTtl),
      localAccountingVerified: rep.localAccountingVerified,
      custodyVerified: rep.custodyVerified,
      obsoleteCounterConfigDetected: rep.obsoleteCounterConfigDetected,
      nonAwsProvidersUnaffected: rep.nonAwsProvidersUnaffected,
      findings: rep.findings.map(decodeFinding),
      guidance: rep.guidance.map(decodeGuidance),
      evaluatedAtUtc: rep.evaluatedAtUtc,
      expiresAtUtc: nullableTimestamp(rep.expiresAtUtc),
    },
  };
}

export function decodeBedrockRenewal(raw: unknown): BedrockRenewalResult {
  const row = exact(raw, 'activated', 'nextConfigurationSha256', 'newExpirationUtc', 'failureCode', 'message');
  if (typeof row.activated !== 'boolean' ||
      typeof row.failureCode !== 'string' || !failureCodes.has(row.failureCode)) {
    throw invalid();
  }
  const nextSha = row.nextConfigurationSha256 === null ? null : row.nextConfigurationSha256;
  if (nextSha !== null && (typeof nextSha !== 'string' || !digest(nextSha))) throw invalid();
  return {
    activated: row.activated,
    nextConfigurationSha256: nextSha,
    newExpirationUtc: nullableTimestamp(row.newExpirationUtc),
    failureCode: row.failureCode as BedrockReadinessFailureCode,
    message: nullableString(row.message),
  };
}

export function fetchBedrockReadiness(request: Request, workspace: string, signal?: AbortSignal): Promise<BedrockReadinessResponse> {
  return request(bedrockReadinessPath(workspace), raw => decodeBedrockReadiness(raw, workspace), { signal });
}

export function activateBedrockRenewal(
  request: Request,
  workspace: string,
  expectedConfigurationSha256: string,
  signal?: AbortSignal,
): Promise<BedrockRenewalResult> {
  if (!digest(expectedConfigurationSha256)) {
    return Promise.reject(new ApiError(0, 'Expected configuration SHA-256 must be 64 hexadecimal characters.'));
  }
  return request(bedrockRenewPath(workspace), decodeBedrockRenewal, {
    method: 'POST',
    body: { expectedConfigurationSha256 },
    signal,
  });
}
