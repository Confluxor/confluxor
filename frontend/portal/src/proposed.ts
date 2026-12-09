export const configuration = [
  { module: 'providers', capability: 'Provider registration, endpoint recipients and enablement', availability: 'Approved generations in Installation administration', authority: 'Installation configuration and action grants', activation: 'Validate an enrolled configuration and select it for Worker restart' },
  { module: 'models', capability: 'Model revision, context limits, role assignments and discovery', availability: 'Approved generations and adapter-specific discovery', authority: 'Separate configuration or discovery grants', activation: 'Model evidence and limits come from the exact enrolled configuration' },
  { module: 'credentials', capability: 'Subscription sign-in, OAuth, API keys, IAM, local inference and rotation', availability: 'Configured credential backends and provider-specific external tools', authority: 'Credential operator', activation: 'Backend validates the reference and qualification' },
  { module: 'routing', capability: 'Execution routes, fallback, containment and native or isolated profiles', availability: 'Deployment configuration', authority: 'Platform operator', activation: 'Validate route, execution and funding eligibility independently' },
  { module: 'funding', capability: 'Global limits, provider billing, capacity, expenditure and cross-workspace allocations', availability: 'Global browser contract unavailable', authority: 'Funding operator', activation: 'Workspace-level financial authority remains server-enforced' },
  { module: 'identity', capability: 'OIDC, platform operators, provisioning and workspace administrator assignment', availability: 'Deployment configuration and operator tools', authority: 'Identity operator', activation: 'Identity issuer and current membership validated by Worker' },
  { module: 'governance', capability: 'Rules, journal evidence, eligibility, independent owner assurance and containment', availability: 'Deployment policy and scoped audit tools', authority: 'Security operator or separately authenticated owner', activation: 'Foundational controls and production exception eligibility are enforced server-side' },
  { module: 'infrastructure', capability: 'Host, storage, database, backup and maintenance configuration', availability: 'Deployment and recovery tools', authority: 'Infrastructure operator', activation: 'Use deployment-specific verification and recovery' },
  { module: 'observability', capability: 'Sampling, retention, exporters and incident destinations', availability: 'Deployment configuration', authority: 'Telemetry operator', activation: 'Export remains destination-bound and separately authorized' },
  { module: 'recovery', capability: 'Instance notification history, unresolved operations and recovery', availability: 'Scoped records or operations tools', authority: 'Workspace or recovery operator', activation: 'Exact existing receipts require current authority' },
];
export type ProposedConfigurationKind = 'providers' | 'models' | 'credentials' | 'routing' | 'funding' |
  'identity' | 'governance' | 'infrastructure' | 'observability' | 'recovery';
export type ProposedConfigurationRevision<T> = {
  scope: { kind: 'platform' } | { kind: 'workspace'; workspace: string };
  kind: ProposedConfigurationKind;
  revision: string;
  asOfUtc: string;
  values: Readonly<T>;
  activation: 'active' | 'pending' | 'failed' | 'rolled-back';
  capabilities: readonly ('read' | 'validate' | 'submit' | 'activate' | 'rollback')[];
};
export type ProposedConfigurationChange<T> = {
  operation: string;
  expectedRevision: string;
  reason: string;
  desired: Readonly<T>;
};
export type ProposedConfigurationPlan = {
  digest: string; expiresAtUtc: string; requiresRestart: boolean;
  diagnostics: readonly { field: string; severity: 'warning' | 'error'; message: string }[];
  evidenceReceipt: string;
};
export type ProposedCredentialStatus = {
  reference: string; mechanism: string; state: 'available' | 'unavailable' | 'expired';
  expiresAtUtc: string | null; rotationState: string;
};
