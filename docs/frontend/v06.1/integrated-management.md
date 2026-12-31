# Private integration of the Worker and unified portal

The Worker can serve the compiled console and its public OAuth configuration. Supply the build output through `CONFLUXOR_MANAGEMENT_CONSOLE_ASSETS` and the public client registration through `CONFLUXOR_MANAGEMENT_CONSOLE_REGISTRATION`. Use an exact HTTPS origin and `/console/callback`. The deployment can omit assets entirely. The Worker loads a bounded set of regular files at startup and requires secure ownership and permissions. Node is a build and verification dependency.

## Installation reads

Set `CONFLUXOR_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID` and `CONFLUXOR_MANAGEMENT_INSTALLATION_GRANTS_FILE` to enable human installation projections on a Worker with durable governance storage and client-bound verified identities. A configured telemetry source must identify the same deployment. The grant file uses a canonical absolute path on trusted storage. Each grant identifies a linked human principal and one operation. The deployment operator stages the declaration in a private service directory and activates its exact UTF-8 SHA-256 through the Worker command below. Use `uninitialized` as the previous activation receipt on first installation. A staged declaration with a different digest suspends projections until activation. Preserve the stable lease file, the active pointer and its linked receipts with the declaration.

```text
dotnet Confluxor.Worker.dll installation-grants activate ABSOLUTE_FILE DEPLOYMENT_UUID PREVIOUS_RECEIPT APPROVED_SHA256
```

The local operator must have access to the protected service directory. A successful activation atomically records the approved revision and links it to the preceding local operator receipt. An interrupted preparation may leave an unreferenced receipt. Trace committed transitions from the active pointer. A concurrent response handoff prevents activation from acknowledging a withdrawal until the response relinquishes its lease. The command returns the immutable activation UUID. Supply it as the previous receipt for the next change. Exact replay returns the same UUID. To recover a lost response, run `installation-grants status ABSOLUTE_FILE DEPLOYMENT_UUID`. A declaration that returns to a previous digest still has a new receipt. Rerun a refused activation with the expected receipt after the handoff. The five-second response write deadline limits slow clients.

```json
{
  "version": 1,
  "deployment": "11111111-1111-4111-8111-111111111111",
  "grants": [
    {
      "principal": "22222222-2222-4222-8222-222222222222",
      "operation": "installation.observability.read"
    }
  ]
}
```

| CLI command | Worker route | Token scope and additional authority |
| --- | --- | --- |
| `platform capabilities` | `GET /api/v1/session/capabilities` | `identity:read`. Each operation listed also requires its token scope and installation grant. |
| `platform create-workspace OPERATION GRANT_SHA256 DISPLAY_NAME` | `POST /api/v1/platform/workspaces/changes` | Requires `platform:workspaces:create` and `installation.workspaces.create`. Creates the requester's team workspace with its initial display name. [Creation contract](team-workspace-creation.md) |
| `platform incidents` | `GET /api/v1/platform/observability/incidents` | `platform:incidents:read` and `installation.incidents.read`. Reads configured installation incident totals with current evaluation coverage. [Installation incidents](installation-incidents.md) |
| `platform trust` | `GET /api/v1/platform/trust` | `platform:trust:read` and `installation.trust.read`. Discloses the installed policy, verified request assessment, Worker-hop TLS version if known, and optional retained HTTP 401/403 response counts. [Trust contract](installation-trust.md) |
| `platform queue` | `GET /api/v1/platform/queue` | `platform:queue:read` and `installation.queue.read`. Returns readiness, capacity and aggregate counts for the Worker-local diagnostic queue. [Queue contract](installation-queue.md) |
| `platform runtime` | `GET /api/v1/platform/runtime` | `platform:observe` plus both `installation.observability.read` and `installation.runtime.read`. Returns up to 60 timestamped aggregate CPU, resident memory and scheduler measurements. Nearest-rank latency distributions use retained completed spans grouped by a closed set of engine operations. Each group reports its sample size. Missing observations remain unknown. |
| `platform observability` | `GET /api/v1/platform/observability` | `platform:observe` and `installation.observability.read`. Returns service readiness, time and a nullable infrastructure sample. |
| `platform configuration` | `GET /api/v1/platform/configuration` | `platform:configuration:read` and `installation.configuration.read`. Returns effective startup admission, dispatch, publication and disabled-provider settings with their policy digest. |
| `platform providers` | `GET /api/v1/platform/providers` | `platform:providers:read` and `installation.providers.read`. Reads registered capabilities and a known configured model without acquiring a provider or contacting a service. |
| `platform routing` | `GET /api/v1/configuration/installation/routing/engineering` and exact POST `declare`, `activate` | Dedicated routing authority selects enrolled ranking and named role bindings for the next Worker start. [Engineering routing](engineering-routing.md) |
| `platform execution` | `GET /api/v1/configuration/installation/execution/engineering` and exact POST `declare`, `activate` | Dedicated execution authority selects the approved stock Build partition for the next Worker start. [Engineering execution](engineering-execution.md) |
| `platform telemetry-profile` | `GET /api/v1/configuration/installation/telemetry/operations` with exact POST `stage`, `activate`, `rollback` | Current dedicated telemetry read and management permissions select approved sampling profiles for Worker restart. [Telemetry profiles](telemetry-profiles.md) |
| `platform recovery-receipt` | `GET /api/v1/platform/recovery/receipts` for exact workspace, job, dispatch and version | Current installation recovery read and named workspace administration retrieve a confirmed settlement. [Recovery receipts](recovery-receipts.md) |
| `platform provider-registration` | `GET /api/v1/platform/provider-registrations` and scoped POST `declare`, `activate` | Separate registration read and management authority. Select one approved signed provider change for restart. [Provider registrations](provider-registration.md) |
| `platform model-qualification PROVIDER` | `GET /api/v1/platform/providers/model-qualification?provider=PROVIDER` | On-demand current model observation under provider inventory authority. [Model qualification](provider-model-qualification.md) |
| `platform models-receipt PROVIDER` | `POST /api/v1/platform/providers/{provider}/models/receipt` | Model metadata and versioned page evidence under separate discovery and read grants. [Model discovery](provider-model-discovery.md) |
| `platform verify-credential-custody OPERATION REF VERSION RECEIPT` | `POST /api/v1/platform/credential-references/{ref}/custody-verification` | Separately granted local proof for the exact redacted reference. [Custody](../../deployment/provider-credential-references.md) |
| `platform provider-config` | `GET /api/v1/platform/provider-configuration` and scoped POST `plan`, `stage`, `activate`, `rollback` | Separate configuration, read and corresponding engineering effect grants. Select a currently qualified enrolled provider/model composition for the next restart. [Lifecycle](provider-configuration.md) |
| `platform models PROVIDER` | `POST /api/v1/platform/providers/{provider}/models` | Separate current provider-read and discovery grants, scopes and an explicitly enrolled metadata adapter. |
| `platform governance-rules` | `GET /api/v1/platform/governance/rules` | Requires the governance token scope and installation grant. Returns the version, fixed denial and consequence text of each foundational rule from the same registry used at the owner exception boundary. |
| `platform governance` | `GET /api/v1/platform/governance` | `platform:governance:read` and `installation.governance.read`. Reads the most recent 100 retained operational decisions for this deployment. Actor identities, tenant events and exception contents are excluded from this projection. |
| `platform finance` | `GET /api/v1/platform/finance` | `platform:finance:read` and `installation.finance.read`. Lists global accounting ceilings, recorded consumption and reservations as exact decimal strings. Each account retains its resource and unit. |
| `platform ceiling OPERATION ACCOUNT EXPECTED_VERSION CEILING` | `POST /api/v1/platform/finance/ceiling` | Requires the current finance read and manage token scopes and both installation grants. Changes only opted-in global USD monetary or prepaid accounts, within the declared maximum and above committed exposure. |
| `platform billing-reconcile WORKSPACE JOB RECEIPT EXPECTED_VERSION` | `POST /api/v1/platform/billing/reconciliation` | Reconciles a previously recorded terminal execution receipt. Requires `installation.finance.reconcile`, `installation.finance.read`, corresponding token scopes and current administration of that workspace. |
| `platform allocation metered\|prepaid [create / transfer / reverse]` | `GET/POST /api/v1/configuration/installation/funding/{metered\|prepaid}` | Versioned workspace allocation changes within an enrolled global USD ceiling. [Allocation contract](funding-allocations.md) |
| `workspace allowance OPERATION FUNDING LIMIT_USD OPENING_CONSUMED_USD` | `PUT /api/v1/workspaces/{workspace}/funding-allowances/{operation}` | Registers the selected workspace allowance through its existing scheduler. Preserve the operation UUID when replaying after a lost reply. |
| `workspace providers` and `workspace restrict-providers` | `GET/POST /api/v1/configuration/workspaces/{workspace}/providers/eligibility` | Current scoped installation delegation, token scopes and workspace administration. [Provider eligibility contract](workspace-provider-policy.md) |
| `workspace provider-readiness` | `GET /api/v1/configuration/workspaces/{workspace}/providers/readiness` | Same access as `workspace providers`. Reads what is configured, verified or blocking for each installed provider. [Readiness contract](provider-readiness.md) |
| `workspace delegated-providers` | `GET /api/v1/workspaces/{id}/delegations/provider-eligibility` | Requires the recipient's effective provider-read delegation, current workspace membership and recipient token scope. The administrator lifecycle uses `workspace provider-delegation` and `workspace change-provider-delegation`. [Delegation](workspace-provider-delegations.md) |
| `workspace list` | `GET /api/v1/session/workspaces` | The current human principal's active and invited workspace memberships. Use an exclusive UUID cursor and a page size from 1 through 100. |

Platform commands can run before workspace selection. The projections contain no tenant execution identifiers, prompts, credentials or per-member financial details. The Worker requires the journal before returning a granted response, seals the serialized payload, checks current grants, identity and any configured running credential epoch immediately before writing it, and records the server-side write. A TLS-only withdrawal can deny the read after connection admission. The standalone session-capabilities response keeps its existing fields and checks any configured epoch at its body handoff. [Installation read verification](../../verification/v06-installation-read-epoch.md) An interrupted write may have reached the client. The server does not have proof of client consumption.

The optional `CONFLUXOR_MANAGEMENT_CONSOLE_OWNER_REGISTRATION` file describes a separately enrolled public client. Its issuer, client and resource must match the authenticated owner configuration. Its sole scope is `installation:bootstrap` and its callback must equal the ordinary console callback. The Worker supplies the configured authentication context on `/console/owner-registration`. Infrastructure owns all public registration and grant files.

## Configuration and personal onboarding

The owner uses the separate bootstrap registration for the initial personal workspace. Workspace membership and installation grants are checked independently. The original headless and static-console paths use the same server state and receipts. [Owner enrollment and recovery](personal-bootstrap.md)

The CLI and console can inspect enrolled stock engineering configurations, stage a generation against its exact inventory digest, activate a reviewed stage or roll back to a retained activation. The service loads that selection on restart. Activation of a bounded stop policy follows the same version and ownership contract. Operational evidence distinguishes the configured selection from the running generation. The operator retains control of the available versioned declarations and credentials. [Stop and restart controls](stop-policy-plan.md)

Workspace administrators can rename an explicitly enrolled workspace using its current revision and the naming policy digest. Both the settings view and the directory use the committed label. Personal governance queries return only current assigned-run evidence from the operational window, with separately held archives under their existing custody. [Workspace display names](workspace-names.md) · [Personal run governance](personal-run-governance.md) · [Assigned-run provider evidence](personal-provider-evidence.md) · [Provider discovery](provider-model-discovery.md)

## Qualification

The isolated portal tests and the integrated Worker/CLI journeys have separate receipts. To execute the integrated portal profile on a clean frozen checkout use `frontend/portal/verify-owner-native.sh "$(git rev-parse HEAD)" --integrated`. It requires the native browser and disposable PostgreSQL prerequisites. The profile checks exact test identities, including repeated parameterized cases, and checks critical module coverage individually. Visual candidate captures require separate owner review before they can serve as expectations. Private integration readiness still requires the cumulative V06 acceptance, all management contracts and the final website rerun.
