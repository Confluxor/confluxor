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

export type BedrockEligibleModelInfo = {
  modelId: string;
  modelRevision: string | null;
  region: string;
  localAccountingMechanism: string;
  localAccountingVerified: boolean;
};

export type BedrockConfiguredTarget = {
  accountId: string | null;
  region: string | null;
  modelId: string | null;
  eligibleRegions: string[];
  eligibleModels: BedrockEligibleModelInfo[];
};

export type BedrockStagedRenewalStatus = {
  present: boolean;
  valid: boolean;
  expiresAtUtc: string | null;
  failureCode: BedrockReadinessFailureCode;
  message: string | null;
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
  currentConfigurationSha256: string | null;
  qualifiedConfigurationSha256: string | null;
  configuredTarget: BedrockConfiguredTarget | null;
  stagedRenewal: BedrockStagedRenewalStatus | null;
  stsExpiresAtUtc: string | null;
  qualificationExpiresAtUtc: string | null;
  effectiveExpiresAtUtc: string | null;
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

export type BedrockPreflightInput = {
  accountId: string;
  region: string;
  modelId: string;
};

export type BedrockStageInput = {
  accessKeyId: string;
  secretAccessKey: string;
  sessionToken: string;
  expirationUtc: string;
};

export type BedrockStageResult = {
  staged: boolean;
  stagedExpirationUtc: string | null;
  currentConfigurationSha256: string | null;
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
const accessStatusMap: Record<string, number> = {
  ok: 200,
  unauthorized: 401,
  forbidden: 403,
  notFound: 404,
  serviceUnavailable: 503,
};

const invalid = () => new ApiError(0, 'Bedrock readiness response could not be verified.');

const awsKeyPattern = /\b(?:AKIA|ASIA)[A-Z0-9_]{12,}\b/g;
const awsSessionPattern = /FwoGZXIvYXdz[A-Za-z0-9/+=_-]+/g;

export function scrubBedrockSecrets(text: string): string {
  return text.replace(awsKeyPattern, '[REDACTED]').replace(awsSessionPattern, '[REDACTED]');
}

export function isValidAwsAccountId(value: string): boolean {
  return /^\d{12}$/.test(value);
}

export function isChinaAwsRegion(region: string): boolean {
  return region.trim().toLowerCase().startsWith('cn-');
}

function normalizeUtcIso(value: string): string | null {
  const parsed = Date.parse(value);
  if (!Number.isFinite(parsed)) return null;
  const iso = new Date(parsed).toISOString().replace('.000Z', 'Z');
  return utcTimestamp(iso) ? iso : null;
}

export function parseStsCredentialJson(rawText: string): BedrockStageInput {
  let parsed: unknown;
  try {
    parsed = JSON.parse(rawText);
  } catch {
    throw new ApiError(0, 'Invalid JSON. Paste output from aws sts assume-role or aws configure export-credentials.');
  }
  const root = record(parsed);
  const source = Object.hasOwn(root, 'Credentials') && root.Credentials !== null && typeof root.Credentials === 'object'
    ? record(root.Credentials)
    : root;

  const accessKeyId = typeof source.AccessKeyId === 'string'
    ? source.AccessKeyId.trim()
    : typeof source.accessKeyId === 'string'
      ? source.accessKeyId.trim()
      : '';
  const secretAccessKey = typeof source.SecretAccessKey === 'string'
    ? source.SecretAccessKey.trim()
    : typeof source.secretAccessKey === 'string'
      ? source.secretAccessKey.trim()
      : '';
  const sessionToken = typeof source.SessionToken === 'string'
    ? source.SessionToken.trim()
    : typeof source.sessionToken === 'string'
      ? source.sessionToken.trim()
      : '';
  const rawExpiration = typeof source.Expiration === 'string'
    ? source.Expiration.trim()
    : typeof source.expiration === 'string'
      ? source.expiration.trim()
      : typeof source.expirationUtc === 'string'
        ? source.expirationUtc.trim()
        : '';
  const expirationUtc = rawExpiration ? (utcTimestamp(rawExpiration) ? rawExpiration : normalizeUtcIso(rawExpiration) ?? '') : '';

  if (!accessKeyId || !secretAccessKey || !sessionToken || !expirationUtc) {
    throw new ApiError(0, 'STS JSON must include AccessKeyId, SecretAccessKey, SessionToken, and Expiration.');
  }
  if (/^AKIA/i.test(accessKeyId)) {
    throw new ApiError(0, 'Static IAM access keys (AKIA*) are prohibited. Provide short-lived STS credentials (ASIA*).');
  }
  return { accessKeyId, secretAccessKey, sessionToken, expirationUtc };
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

function nullableDigest(value: unknown): string | null {
  if (value === null) return null;
  if (typeof value !== 'string' || !digest(value)) throw invalid();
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

function decodeEligibleModel(raw: unknown): BedrockEligibleModelInfo {
  const row = exact(raw, 'modelId', 'modelRevision', 'region', 'localAccountingMechanism', 'localAccountingVerified');
  if (typeof row.modelId !== 'string' || typeof row.region !== 'string' ||
      typeof row.localAccountingMechanism !== 'string' || typeof row.localAccountingVerified !== 'boolean') {
    throw invalid();
  }
  return {
    modelId: scrubBedrockSecrets(row.modelId),
    modelRevision: nullableString(row.modelRevision),
    region: scrubBedrockSecrets(row.region),
    localAccountingMechanism: scrubBedrockSecrets(row.localAccountingMechanism),
    localAccountingVerified: row.localAccountingVerified,
  };
}

function decodeConfiguredTarget(raw: unknown): BedrockConfiguredTarget | null {
  if (raw === null) return null;
  const row = exact(raw, 'accountId', 'region', 'modelId', 'eligibleRegions', 'eligibleModels');
  if (!Array.isArray(row.eligibleRegions) || !Array.isArray(row.eligibleModels)) throw invalid();
  const eligibleRegions = row.eligibleRegions.map(item => {
    if (typeof item !== 'string') throw invalid();
    return scrubBedrockSecrets(item);
  });
  return {
    accountId: nullableString(row.accountId),
    region: nullableString(row.region),
    modelId: nullableString(row.modelId),
    eligibleRegions,
    eligibleModels: row.eligibleModels.map(decodeEligibleModel),
  };
}

function decodeStagedRenewal(raw: unknown): BedrockStagedRenewalStatus | null {
  if (raw === null) return null;
  const row = exact(raw, 'present', 'valid', 'expiresAtUtc', 'failureCode', 'message');
  if (typeof row.present !== 'boolean' || typeof row.valid !== 'boolean' ||
      typeof row.failureCode !== 'string' || !failureCodes.has(row.failureCode)) {
    throw invalid();
  }
  return {
    present: row.present,
    valid: row.valid,
    expiresAtUtc: nullableTimestamp(row.expiresAtUtc),
    failureCode: row.failureCode as BedrockReadinessFailureCode,
    message: nullableString(row.message),
  };
}

function decodeStatus(value: unknown): number {
  if (typeof value === 'number' && Number.isSafeInteger(value)) return value;
  if (typeof value === 'string' && Object.hasOwn(accessStatusMap, value)) return accessStatusMap[value]!;
  throw invalid();
}

export const bedrockReadinessPath = (workspace: string): string =>
  '/api/v1/configuration/workspaces/' + id(workspace) + '/providers/bedrock/readiness';

export const bedrockPreflightPath = (workspace: string): string =>
  '/api/v1/configuration/workspaces/' + id(workspace) + '/providers/bedrock/preflight';

export const bedrockStagePath = (workspace: string): string =>
  '/api/v1/configuration/workspaces/' + id(workspace) + '/providers/bedrock/stage';

export const bedrockRenewPath = (workspace: string): string =>
  '/api/v1/configuration/workspaces/' + id(workspace) + '/providers/bedrock/renew';

export function decodeBedrockReadiness(raw: unknown, workspace: string): BedrockReadinessResponse {
  const row = exact(raw, 'status', 'workspaceId', 'report', 'denialReason');
  const status = decodeStatus(row.status);
  if (!sameId(row.workspaceId, workspace)) throw invalid();
  const denialReason = nullableString(row.denialReason);
  if (row.report === null) {
    return { status, workspaceId: workspace, report: null, denialReason };
  }
  const rep = exact(
    row.report,
    'state', 'sessionState', 'verifiedAccountId', 'verifiedRegion', 'verifiedModelId',
    'remainingSessionTtl', 'localAccountingVerified', 'custodyVerified',
    'obsoleteCounterConfigDetected', 'nonAwsProvidersUnaffected',
    'findings', 'guidance', 'evaluatedAtUtc', 'expiresAtUtc',
    'currentConfigurationSha256', 'qualifiedConfigurationSha256',
    'configuredTarget', 'stagedRenewal',
    'stsExpiresAtUtc', 'qualificationExpiresAtUtc', 'effectiveExpiresAtUtc',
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
    status,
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
      currentConfigurationSha256: nullableDigest(rep.currentConfigurationSha256),
      qualifiedConfigurationSha256: nullableDigest(rep.qualifiedConfigurationSha256),
      configuredTarget: decodeConfiguredTarget(rep.configuredTarget),
      stagedRenewal: decodeStagedRenewal(rep.stagedRenewal),
      stsExpiresAtUtc: nullableTimestamp(rep.stsExpiresAtUtc),
      qualificationExpiresAtUtc: nullableTimestamp(rep.qualificationExpiresAtUtc),
      effectiveExpiresAtUtc: nullableTimestamp(rep.effectiveExpiresAtUtc),
    },
  };
}

export function computeEffectiveBedrockExpiry(report: BedrockReadinessReport): string | null {
  if (report.stsExpiresAtUtc === null) return null;
  if (report.qualifiedConfigurationSha256 !== null && report.qualificationExpiresAtUtc === null) return null;
  const candidates = [report.stsExpiresAtUtc];
  if (report.qualificationExpiresAtUtc !== null) candidates.push(report.qualificationExpiresAtUtc);
  if (report.effectiveExpiresAtUtc !== null) candidates.push(report.effectiveExpiresAtUtc);
  let earliest = candidates[0]!;
  let earliestMs = Date.parse(earliest);
  for (let i = 1; i < candidates.length; i++) {
    const candidate = candidates[i]!;
    const ms = Date.parse(candidate);
    if (ms < earliestMs) {
      earliest = candidate;
      earliestMs = ms;
    }
  }
  return earliest;
}

export function computeLastUsableBedrockExpiry(
  report: BedrockReadinessReport,
  effectiveExpiry: string | null,
): string | null {
  if (effectiveExpiry === null || report.expiresAtUtc === null) return null;
  return Date.parse(report.expiresAtUtc) <= Date.parse(effectiveExpiry)
    ? report.expiresAtUtc
    : effectiveExpiry;
}

export function decodeBedrockRenewal(raw: unknown): BedrockRenewalResult {
  const row = exact(raw, 'activated', 'nextConfigurationSha256', 'newExpirationUtc', 'failureCode', 'message');
  if (typeof row.activated !== 'boolean' ||
      typeof row.failureCode !== 'string' || !failureCodes.has(row.failureCode)) {
    throw invalid();
  }
  return {
    activated: row.activated,
    nextConfigurationSha256: nullableDigest(row.nextConfigurationSha256),
    newExpirationUtc: nullableTimestamp(row.newExpirationUtc),
    failureCode: row.failureCode as BedrockReadinessFailureCode,
    message: nullableString(row.message),
  };
}

export function decodeBedrockStage(raw: unknown): BedrockStageResult {
  const row = exact(raw, 'staged', 'stagedExpirationUtc', 'currentConfigurationSha256', 'failureCode', 'message');
  if (typeof row.staged !== 'boolean' ||
      typeof row.failureCode !== 'string' || !failureCodes.has(row.failureCode)) {
    throw invalid();
  }
  return {
    staged: row.staged,
    stagedExpirationUtc: nullableTimestamp(row.stagedExpirationUtc),
    currentConfigurationSha256: nullableDigest(row.currentConfigurationSha256),
    failureCode: row.failureCode as BedrockReadinessFailureCode,
    message: nullableString(row.message),
  };
}

export function fetchBedrockReadiness(request: Request, workspace: string, signal?: AbortSignal): Promise<BedrockReadinessResponse> {
  return request(bedrockReadinessPath(workspace), raw => decodeBedrockReadiness(raw, workspace), { signal });
}

export function preflightBedrockSelection(
  request: Request,
  workspace: string,
  input: BedrockPreflightInput,
  signal?: AbortSignal,
): Promise<BedrockReadinessResponse> {
  const accountId = input.accountId.trim();
  const region = input.region.trim();
  const modelId = input.modelId.trim();
  if (!isValidAwsAccountId(accountId)) {
    return Promise.reject(new ApiError(0, 'AWS account ID must be exactly 12 digits.'));
  }
  if (!region) {
    return Promise.reject(new ApiError(0, 'AWS region is required.'));
  }
  if (isChinaAwsRegion(region)) {
    return Promise.reject(new ApiError(0, 'China AWS partition regions (cn-*) are unsupported and blocked.'));
  }
  if (!modelId) {
    return Promise.reject(new ApiError(0, 'Bedrock model ID is required.'));
  }
  return request(bedrockPreflightPath(workspace), raw => decodeBedrockReadiness(raw, workspace), {
    method: 'POST',
    body: { accountId, region, modelId },
    signal,
  });
}

export function stageBedrockCredentials(
  request: Request,
  workspace: string,
  input: BedrockStageInput,
  signal?: AbortSignal,
): Promise<BedrockStageResult> {
  const accessKeyId = input.accessKeyId.trim();
  const secretAccessKey = input.secretAccessKey.trim();
  const sessionToken = input.sessionToken.trim();
  const expirationUtc = input.expirationUtc.trim();
  if (/^AKIA/i.test(accessKeyId)) {
    return Promise.reject(new ApiError(0, 'Static IAM access keys (AKIA*) are prohibited. Provide short-lived STS credentials (ASIA*).'));
  }
  if (!/^ASIA/i.test(accessKeyId)) {
    return Promise.reject(new ApiError(0, 'AWS access key ID must be a short-lived STS temporary key (ASIA*).'));
  }
  if (!secretAccessKey) {
    return Promise.reject(new ApiError(0, 'AWS STS secret access key is required.'));
  }
  if (!sessionToken || sessionToken.length > 4096) {
    return Promise.reject(new ApiError(0, 'AWS STS session token must be 1 to 4096 characters.'));
  }
  if (!utcTimestamp(expirationUtc)) {
    return Promise.reject(new ApiError(0, 'AWS STS expiration must be a valid UTC ISO-8601 timestamp ending in Z or +00:00.'));
  }
  return request(bedrockStagePath(workspace), decodeBedrockStage, {
    method: 'POST',
    body: { accessKeyId, secretAccessKey, sessionToken, expirationUtc },
    signal,
  });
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
