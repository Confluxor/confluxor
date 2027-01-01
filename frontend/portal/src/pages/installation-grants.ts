export const engineeringRead = 'installation.engineering.read';
export const engineeringChanges = ['stage','activate','rollback'].map(v => 'installation.engineering.'+v);
export const providerConfigurationGrant = 'installation.providers.configure';
export const queueGrant = 'installation.queue.read';
export const trustGrant = 'installation.trust.read';
export const teamWorkspaceGrant = 'installation.workspaces.create';
export const incidentGrant = 'installation.incidents.read';
export const providerRegistrationRead = 'installation.providers.registration.read';
export const providerRegistrationManage = 'installation.providers.registration.manage';
export const providerSignInRead = 'installation.providers.sign-in.read';
export const providerSignInManage = 'installation.providers.sign-in.manage';

export const lifecycleActions = ['stage','activate','rollback'] as const;

export const credentialRead='installation.credentials.read';

export const credentialValidate='installation.credentials.validate';
export const credentialVerifyCustody='installation.credentials.verify-custody';

export const runtimeGrant='installation.runtime.read';

export const infrastructureGrant='installation.infrastructure.read';

export const billingGrant='installation.finance.reconcile';

export const auditGrant = 'installation.governance.read';
export const financeManage = 'installation.finance.manage';
export const financeGrant = 'installation.finance.read';
export const planGrant = 'installation.configuration.plan';
export const configurationGrant = 'installation.configuration.read';
export const discoveryGrant='installation.providers.discover';
export const providerGrant = 'installation.providers.read';
export const observabilityGrant = 'installation.observability.read';
export const routingRead = 'installation.routing.read';
export const routingManage = 'installation.routing.manage';
export const executionRead = 'installation.execution.read';
export const executionManage = 'installation.execution.manage';
export const recoveryGrant = 'installation.recovery.read';

export const deliveryGrant = 'installation.telemetry.deliveries.read';
export const exceptionsGrant = 'installation.governance.exceptions.read';

export const telemetryProfileRead = 'installation.telemetry.profiles.read';
export const telemetryProfileManage = 'installation.telemetry.profiles.manage';
export const allocationRead = 'installation.finance.allocations.read';
export const allocationManage = 'installation.finance.allocations.manage';

export const qualityGrant = 'installation.telemetry.quality.read', driftGrant = 'installation.telemetry.drift.read';
