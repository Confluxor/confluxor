# Configuration

For the integrated sealed Build options and their dependencies, see [current Build lifecycle](architecture/build-lifecycle-current.md#sealed-build-policy-options). Distinguish configuration examples from qualified operational settings; the current source and release status is [here](current-status.md).

See [metered local token accounting](deployment/metered-local-token-accounting.md)
for signed accounting fields, prerequisites and readiness checks for dedicated Bedrock routes.

For a signed prepaid-only generated Build, configure prepaid USD capacity for the global, provider and applicable workspace scopes, along with enrolled member credit. The Build coordinator also uses one local compute slot for the local verifier. The provider selects the generated inference stages independently. The local coordinator reserves zero monetary credit, and stage accounting uses prepaid debit. [Diagnosis](troubleshooting.md#v06-clarification-and-guardrail-diagnostics)

The V06 branch adds purpose-selected database secret mounts, transport floors and a Windows LocalMachine server certificate pin. Operator decisions about store trust, service identity and exception eligibility must precede activation. [Transport and credential configuration](architecture/cryptographic-inventory.md) · [Service and platform qualification](verification/v06-native-platforms.md)

The portable/default database profiles passed static checks on macOS, Linux and
Windows ARM64/x64; the reference profile passed on both macOS architectures.
[Verification scope](verification/milestone-p-closure.md).

## Precedence and enforcement

The [configuration probe](../tools/ConfluxorHost/ConfluxorHost.cs) loads and
validates settings before registering providers. From lowest to highest, the
layers are built-in `portable` defaults, the selected profile, one explicitly
named JSON file, and the documented environment overrides. An unset value
uses the preceding layer. A supplied section replaces the corresponding
profile section. The parser rejects unknown keys, duplicates, numeric enums,
ambiguous settings and null top-level overrides.

| Environment override | Effect |
| --- | --- |
| `CONFLUXOR_PROFILE` | Selects `portable` or `macosReference` instead of the profile named in the file. |
| `CONFLUXOR_DATA_DIRECTORY` | Replaces the configured data directory with an absolute native path. |
| `CONFLUXOR_RECOVERY_DIRECTORY` | Replaces the configured recovery root with an absolute native path. |

Profiles remain explicit. `portable` starts with zero providers, no
database, an OS-selected local application data directory and a recovery
directory under it. `macosReference` keeps the legacy local PostgreSQL
purposes, Keychain, the historical recovery root, and disabled Codex as the
preferred subscription provider. Explicit references supply credentials
separately and have no fallback. The loader validates path shape without
creating directories or asserting access permissions. See the
[original default profile](deployment/default-profile.md).

Routing represents `subscriptionFirst`, `localFirst`, `costFirst`,
`qualityFirst`, `latencyFirst`, `privacyFirst`, `cloudOnly`,
`offlineOnly`, `explicitProvider` and `weighted`. Weighted objectives
must be unique and their weights must be in (0, 1]. Explicit selection
requires exactly one preferred, enabled provider. The configuration
rejects enabling Codex with `offlineOnly`. Rankings and task-level
preferences await routing implementation. Caller grants and the Core
policy and budget gates apply independently of preferences.

## Worker and provider enablement

The standalone probe consumes [the reference example](../config/providers.json)
or another explicit configuration file. It can represent local process,
loopback HTTP and remote HTTPS endpoints. Codex uses a local process for
remote inference. The C candidate adds optional local loopback chat.
Enabling a registration without a matching adapter fails validation.
Disabled registrations for future adapters are inert. The probe reports
static registry counts and exits. The [heartbeat worker settings](../src/Confluxor.Worker/appsettings.json)
configure only host logging.

## Execution and spending

The qualified-inference catalog binds an exact run and member to a signed deployment, model, recipient and funding. Distinct grants can select different services in one installation. Its durable monetary branch requires a current matching tariff, upstream hard cap and actual charge attribution. No Codex CLI, account or subscription settings participate in a commercial-only or local-only grant.
For direct ChatGPT subscription, the configured output-token limit bounds
accepted results. The current preview may generate and count additional
tokens against the included plan. V1 qualification still requires
independently verified provider settings that prevent both paid-credit
use and additional purchases for the exact app, with no paid fallback.
[Provider boundary](adr/0050-provider-control-boundary-for-bounded-live-inference.md) [Deployment](../deploy/engineering/README.md) · [Financial enforcement](verification/v02-8-financial-boundaries.md)

| Contract | Defaults and enforcement |
| --- | --- |
| `ExecutionAuthorisation` | No allowed modes or task access grants by default. A workspace root limits exact read and write grants. The working directory must be within the effective workspace boundary, where specified, and the runtime must be able to enforce the scope. |
| `SpendingAuthorisation` | `SubscriptionInference`, `AdditionalUsageCredits`, `MonetaryApiSpending`, `PaidFallback`, `FastTier` and `PriorityTier` default to false. A monetary evaluation needs an explicit ceiling and known cost. Monetary dispatch requires matching registered enforcement evidence, upstream cap and an acknowledged scheduled hold. |
| `BudgetPolicy` | Subscription reserve 5%, maximum quota evidence age 60 seconds, spend-control status required, secondary window optional and maximum attempts 1. Optional duration, token and credit ceilings are caller supplied. |
| Credit controls | `RequireNoUsageCreditConsumption` requests confirmed prevention. Codex cannot establish it. Account credit use, quota-reset redemption and monetary API credits are distinct. The budget engine rejects redemption even with a grant. |
| Execution modes | `PureInference` for native tool-free calls and `AgentExecution` for managed agents and delegated runtimes. Codex supports delegated `AgentExecution` only. |

See [execution policy](implementation/07.3-execution-policy.md), [budget policy](implementation/07.4-budget-policy.md) and the [Core contracts](../src/Confluxor.Core/BudgetContracts.cs).

## Codex

[CodexOptions](../src/Confluxor.Providers.Codex/CodexOptions.cs) defaults to the `codex` executable on PATH. A trusted absolute path may be supplied by the caller. Discovery requests time out after 30 seconds, agent execution after 10 minutes and shutdown after 3 seconds by default. An execution request may set its own execution timeout. The coordinated smoke CLI uses 120 seconds for execution and a 210-second coordination deadline. Callers should use an existing working directory and a supported model and reasoning effort from discovery. The adapter uses the default service tier and requests disabled fast and ultrafast modes. [Provider reference](providers/codex.md)

For operator-authorised live discovery, sign in through the Codex CLI using ChatGPT and keep its authentication state outside the checkout.

```bash
codex login
codex login status
```

Auth and quota discovery can expose account data. Keep command output private and use sanitised summaries for evidence.

## PostgreSQL

On supported macOS releases, Confluxor .NET 10 processes select Network.framework for outbound TLS at startup. Keep each published application's `.runtimeconfig.json` with its binaries. Standard launchd and framework-dependent execution select the same shipped configuration. The portable host and file-based database operations select the backend during shared composition. A direct adapter fixture has its own process configuration. The consolidated verifier applies the documented .NET environment setting to those fixtures. The qualified gateway preserves framed replies across prompt peer shutdown within the configured request deadline. [Runtime scope and version](adr/0044-macos-client-transport-initialization.md)

In a portable database connection, `transportPolicy` accepts `compatible` (the default) or `tls13`. `rootCertificateFile` is an absolute public CA path. Both an explicit root and a stricter TLS policy require `tlsMode: "verifyFull"`. Requests for `hybridRequired` fail closed. Configure the selected test/production runtime or migration purpose independently. [Portable PostgreSQL configuration](deployment/portable-postgresql.md)

Use one `database.identity` for the deployment. Without an explicit lineage,
`legacy` configures the identities accepted by migrations 1 and 2. A fresh
PostgreSQL 17 database can use `identity: "orchestrix"` or `"custom"` with
`lineage: "portableV1"`. A custom map specifies separate `production`
and `test` sets, each with `database`, `owner`, `migrator` and `runtime`.
With no connection purposes, the original configuration can still validate
an alternative map as planning data.
[Portable provisioning](deployment/portable-postgresql.md) ·
[Identifier compatibility](deployment/orchestrix-identifier-transition.md)

Each connection declares one of `productionRuntime`, `productionMigration`,
`testRuntime` or `testMigration`, a single TCP `host`, a `port` and an
explicit `tlsMode`. Remote PostgreSQL requires `verifyFull` and SCRAM.
`disableOnLoopback` is restricted to loopback. Role-specific pool ceilings
remain in the [connection adapter](../src/Confluxor.Persistence.PostgreSql/PostgreSqlConnectionOptions.cs).
The existing migrator and acceptance commands retain their explicit legacy
loopback paths.

Select one credential backend per deployment. `environment` requires a unique
`credentialReference` beginning with `CONFLUXOR_SECRET_` for each purpose.
Inject values only into the trusted process. The Codex subprocess strips
this prefix. `legacyKeychain` selects the existing service and account pairs
by purpose and requires native macOS plus literal loopback. The new .NET
reader has static configuration evidence and successful interactive reads of both existing test-purpose entries. [Current acceptance](verification/milestone-p-publication-readiness.md) does not establish unattended or production-purpose access. The existing interactive
[operator workflow](../scripts/postgresql/README.md#native-keychain-retrieval)
has earlier live evidence. `none` is valid for an empty connection list.
The static probe reads no credentials. For `mountedSecret`, set
`database.mountedSecretDirectory` to an absolute path and each
`credentialReference` to a unique lowercase basename of at most 80
characters. Start the basename with a letter and use letters, digits,
hyphens and underscores. The reader opens each component from an already
verified directory descriptor. Symlinks, traversal, group/world-writable
directories and untrusted ownership are refused. Files require a single
link, the process effective UID, mode 0400 or 0600, and a single nonblank
UTF-8 line of up to 4096 total bytes including any terminal newline.
The administrator must present distinct backing files and rotate them
atomically. The application writes no credential files.

The mounted backend supports macOS ARM64/x64 on ownership-enforcing
APFS with deny-only extended ACLs, and Linux ARM64/x64 with the required
native ABI and ext, XFS, Btrfs, tmpfs or overlay filesystem. Linux refuses
filesystem types without established permission semantics. On Windows
select an explicit supported backend. Mounted secrets were exercised
with synthetic files on macOS ARM64. Other platforms and container-mounted
secret runtime behaviour require their own acceptance. The default
Compose probe mounts public configuration alone.
[Platform targets](architecture/platform-portability.md) ·
[macOS ACL API](https://github.com/apple-oss-distributions/Libc/blob/main/posix1e/acl_entry.c) ·
[Linux file metadata API](https://github.com/torvalds/linux/blob/v6.12/include/uapi/linux/stat.h)

## Configuration and composition diagram

The composition probe validates the implemented settings without acquiring
a provider or a credential. Trusted execution supplies a separate grant to
the policy gates. [Provider lifecycle](architecture/providers.md#registration-and-lifecycle)

```mermaid
flowchart TB
    DEFAULT["I · Safe defaults and selected profile"] --> OVERRIDE["I · Explicit configuration file"]
    OVERRIDE --> ENV["I · Documented environment overrides"]
    ENV --> EFFECTIVE["I · Validated effective configuration"]
    EFFECTIVE --> COMPOSE["I · Composition and static startup validation"]
    COMPOSE --> REG["I · Provider registry"]
    COMPOSE --> HOST["I · Host paths and capability checks"]
    HOST --> SECRET["I · Purpose-bound credential backends"]
    REG --> CORE["I · Provider-independent orchestration core"]
    HOST -->|"Capabilities and infrastructure contracts"| CORE
    TASK["X · Task preferences and caller grants"] --> CORE
    CORE --> POLICY["I · Mandatory security and budget gates"]
    POLICY -->|"Eligible and authorised"| EXEC["I · Single eligible dispatch"]
    POLICY -->|"Evidence or authority missing"| STOP["I · Hold dispatch"]
    classDef implemented fill:#eaf2ff,stroke:#3563a1,color:#14263f
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef external fill:#eef0f4,stroke:#68758a,color:#253040
    class DEFAULT,OVERRIDE,ENV,EFFECTIVE,COMPOSE,REG,HOST,SECRET,CORE,POLICY,EXEC,STOP implemented
    class TASK external
```

## Configuration examples

- [macOS reference with disabled Codex](../config/providers.json)
- [Portable configuration with a verified-TLS test connection and an environment reference](deployment/examples/portable.json)
- [Fresh portable PostgreSQL test configuration](deployment/examples/portable-postgresql-test.json)
- [Container probe with inference and persistence disabled](deployment/examples/container.json)

Run `python3 -I -B scripts/check-portable.py check <file>` from the checkout.
Use `python` on Windows. The portable and container examples use illustrative
settings without initiating connections.

## Planned configuration extensions

Use the existing typed deployment/profile schema as the starting contract.
Provider/model identity, reported version, capability evidence, pricing source
and effective date, funding mode and quota provenance must be explicit when
applicable. The current parser does not implement a general pricing catalogue
or the future adapters: do not insert invented keys, model IDs, prices or quotas
into its examples. Unknown data stays unknown and denies an operation when
required by policy. Eligible Codex subscription authentication is one configurable
default; subscription entitlement, API credit and direct billing are independent.

The I draft exposes local management telemetry settings below. Trusted library
composition supplies correlation aliases, a baseline, a sample minimum and
alert rules explicitly. Backend settings and deployment budgets remain open.
Cryptographic minimum policy and capability discovery follow ADR 0020.

### Management telemetry draft

| Environment key | Value |
| --- | --- |
| `CONFLUXOR_MANAGEMENT_TELEMETRY_RETENTION_SECONDS` | Integer from 1 to 31,536,000. |
| `CONFLUXOR_MANAGEMENT_TELEMETRY_CAPACITY` | Integer from 1 to 100,000 retained events. |

Supply both keys to opt in under G's explicit management mode. A partial or
invalid pair fails startup. Both absent keeps task telemetry disabled.
The settings apply only to the process-local journal. Existing queue
persistence and credential settings retain their G contract.
[I implementation](implementation/milestone-i.md)
[Canonical context](project-context.md) · [Final observability requirements](../ROADMAP.md#milestone-i--observability-platform)

## B scheduling configuration boundary

The B candidate takes explicit typed capacity definitions, resource bounds, UTC
windows, priorities, claim limits and lease durations through its library API.
The deployment JSON schema has no new scheduling keys. Trusted composition supplies
an exact-version work resolver and fresh grants; persisted references carry no
authority. Existing defaults and configuration precedence are unchanged.
[Composition and limitations](implementation/milestone-b.md#composition-and-controls)

## Planned team-platform profile

A versioned server profile will compose trusted issuers, work-source
connections, workflow evidence rules, permitted repos and tools, provider
selection and price limits, notifications and reporting retention. Store
credential references in configuration. Bind the profile version to a run
and recheck current membership, revoked grants and capability evidence at
each effect. Clients select among eligible options through the API. Review
the target contract before adding keys to the current schema.
[Configuration and extension contracts](team-platform/spec.md#configuration-and-extension-contracts)

## Loopback chat draft

An OpenAI-compatible adapter can be declared in the portable or reference
profile. This example declares a disabled registration.

```json
{
  "profile": "portable",
  "resources": { "allowLocal": true, "maximumDurationSeconds": 120 },
  "providers": [
    {
      "id": "local-chat",
      "adapter": "openai-compatible",
      "enabled": false,
      "endpoint": { "kind": "localHttp", "address": "http://127.0.0.1:9000/v1/chat/completions" }
    }
  ]
}
```

Before enabling, confirm that the listener is an isolated, tool-free,
non-billable local runtime with no onward disclosure or external side effects.
Set both `enabled` and `isolatedLocalInferenceConfirmed` to `true` on the
registration only when that deployment evidence exists. `resources.allowLocal`
must be enabled and `cloudOnly` is incompatible. An IPv4 or IPv6 literal loopback
address is required. Use the full chat path, with a sibling `/v1/models` health
route. Hostname resolution, proxies, TLS endpoints, credentials, redirects and
alternate providers are outside this profile.

After operator approval and verification, run the explicit invocation below
with approved prompt text on stdin and a model ID valid at the configured listener.
The flag authorises the prompt submission and declares one available local
slot for the invocation. Outputs go to stdout and diagnostics to stderr.
The one-shot tool does not open PostgreSQL. Use B durable scheduling for shared
capacity and persistent reconciliation.

```sh
dotnet run --file tools/ConfluxorHost/ConfluxorHost.cs -- infer config.json local-chat MODEL --approve-one-local-slot < prompt.txt
```

See the [C implementation](implementation/milestone-c.md) for the supported
response subset and the [transport decision](adr/0022-loopback-chat-inference.md)
for trust and cryptographic assumptions.

## Local context library draft

D uses trusted library composition. Supply an explicit project, repository,
revision and task, a controlled local snapshot, exact file grants and per-query
limits. Set `IncludeReviewedHistory` to false to exclude history. To enable
explicit promotion, supply an authority backed by trusted review records.
There are no new startup flags or deployment settings. The original inference
and deployment defaults are preserved. [Local context configuration](implementation/milestone-d.md#library-entry-point)

## Managed tools draft

Trusted hosts can explicitly compose the E library with a repository text
projection and exact per-session operation grants. The existing deployment
profiles do not register it. [Composition and limits](implementation/milestone-e.md)

## Advisory routing draft

Trusted Core callers can set `RoutingPreferences` on each evaluation.
General evaluations use funding-neutral ranking. The reference deployment explicitly selects subscription-first. Weights, observation ages and
minimum coverage are caller options. The host settings schema has no F
entries. A route proposal requires independent admission before any future
dispatch. [Milestone F inputs and defaults](implementation/milestone-f.md)

## Management draft

The worker's explicit `manage` mode reads these startup settings. Management is
disabled by default. The existing worker and provider configuration still use
their original entry points.

| Environment setting | Value |
| --- | --- |
| `CONFLUXOR_MANAGEMENT_CREDENTIAL_BACKEND` | Required. Foreground processes support `environment` or `stdin`, and native Windows can also use `windows-file`. SCM requires `windows-file`. |
| `CONFLUXOR_MANAGEMENT_WINDOWS_GRANT_FILE` | Absolute path to a private NTFS file for `windows-file`. It contains the read and submit frames in the same format as `stdin`. |
| `CONFLUXOR_MANAGEMENT_WINDOWS_DB_SECRET_DIRECTORY` | Absolute, normalized path to a dedicated private local NTFS directory. Required when the Windows SCM service enables PostgreSQL. The selected database profile reads only `production-runtime` or `test-runtime`. Supply a private UTF-8 file up to 4096 bytes with an optional final LF or CRLF. Configure this directory as the sole database credential source. | The reader holds verified ancestor handles while opening the single-link NTFS file without following a reparse point.
| `CONFLUXOR_MANAGEMENT_WINDOWS_CERT_SHA256` | Exact SHA-256 digest of the Windows listener certificate DER in `LocalMachine\My`. Choose this source alone and allow the service identity to use the machine key. |
| `CONFLUXOR_MANAGEMENT_READ_TOKEN` and `CONFLUXOR_MANAGEMENT_SUBMIT_TOKEN` | Required only for `environment`. Use two distinct, randomly generated 32-byte values encoded as 64 hex characters. Supervisor injection only. |
| `CONFLUXOR_MANAGEMENT_CERT_PEM` and `CONFLUXOR_MANAGEMENT_KEY_PEM` | Absolute paths to the provisioned certificate and private key PEMs. The key must have mode 0400 or 0600. Supply a certificate trusted by the client with an IP subject alternative name for `127.0.0.1`. |
| `CONFLUXOR_MANAGEMENT_STATE_DIR` | Absolute path to a dedicated, pre-existing private local directory without links or reparse points. POSIX requires mode 0700. Windows requires fixed local NTFS and the restricted service ACL. Use a separate directory per instance and trust domain. |
| `CONFLUXOR_MANAGEMENT_PORT` | 8443 by default, valid range 1024–65535. |
| `CONFLUXOR_MANAGEMENT_MIN_TLS` | `1.2` by default, or `1.3` for a TLS 1.3 minimum. |
| `CONFLUXOR_MANAGEMENT_CAPACITY` | 256 tasks by default, valid range 1–4096. Includes completed tasks. |
| `CONFLUXOR_MANAGEMENT_POLL_MS` | 1000 ms by default, valid range 250–10000 ms. |

For `stdin`, supply the read token and then the submit token, each as 64 hex
characters followed by a single LF, through supervisor-owned redirected input.
Startup requires both frames within five seconds. Credential files, service
identity and the TLS key's parent directories belong to the trusted supervisor
configuration. Use a dedicated account to avoid sharing process environment
access with an unrelated service. Changes to credentials and certificate require
a deliberate restart. The service does not change stored credentials.

Native Windows ARM64 and x64 verified this SCM management configuration with a private NTFS grant and a pinned machine certificate. The NTFS runtime credential backend has local build evidence. Its unattended PostgreSQL login, rotation and full authenticated workspace deployment retain separate native qualification gates. [Management implementation](implementation/milestone-g.md) · [Windows SCM installation and verification](deployment/windows-native-qualification.md)

## CORE management draft

The regular management listener can optionally verify scoped API tokens and
enable durable clarification routes. The operator supplies issuer public keys,
verified identity mappings and independent transport and signature requirements.
The reference profile needs no new setting. See the
[CORE identity and storage configuration](implementation/milestone-core.md#direct-management-api).


### Identity policy and trust withdrawal

On Windows, stage the management identity configuration and current revocation file under a dedicated local NTFS directory. The Worker opens each through a verified single-link file handle. Reserve write authority to the trusted service supervisor. Coordinate atomic replacement with active readers and retain the startup withdrawal floor. The stock Windows engineering catalog likewise requires private local NTFS configuration, bare source, tool and output roots. [Native Windows setup](deployment/windows-native-qualification.md#batch-2-engineering-and-cms-checks)


The management identity file accepts `PolicyVersion: 1`. Omitting the version selects the existing version 1 profile. Each dimension, `Transport` and `Signature`, accepts `Classical`, `PostQuantumRequired` or `HybridRequired`. A hybrid requirement needs independently verified hybrid evidence for that dimension. The stock listener reports classical TLS evidence. Each issuer key pins one signing algorithm through its optional `Algorithm` field. Existing keys default to `RS256`; `PS256` selects RSA-PSS with SHA-256. The token header must match that pin. Enabling live key withdrawal requires one identifier per public key within each issuer. The built-in verifiers use platform RSA. Deployments requiring hybrid or post-quantum evidence remain ineligible on that path. `GET /health/identity-crypto` exposes the version and assessment for each dimension. The signature status on this credential-free health route is unverified. Unsupported configured policy versions prevent startup.

The optional Admin trust read requires the active grant `installation.trust.read` and token scope `platform:trust:read`. It reports the policy already installed by these settings. Its HTTP response counters depend on the optional runtime sampler. [Installation trust observation](frontend/v06.1/installation-trust.md)

Direct user and service identification use separate scopes. Deployments with
an atomic scheduler store or an explicit `CONFLUXOR_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID`
require an available governance decision journal for these requests.
Standalone identity with neither setting retains the same transport, scope
and withdrawal checks. [Direct management API](implementation/milestone-core.md#direct-management-api)

`ClockSkewSeconds` defaults to zero. An explicit value from 0 through 60 permits an issue or start time that far ahead of the worker clock. Expiry is strict, the configured 1–900 second maximum lifetime still applies, and expiry must follow both issue and start.

Operators can configure `RevocationFile` as an absolute path owned by the trusted supervisor. When configured, startup requires a complete version 1 file. For example, before any withdrawals its contents are:

```json
{"Version":1,"Issuers":[],"Keys":[],"Principals":[]}
```

An `Issuers` entry is the exact configured issuer. A `Keys` entry has an `Issuer` and its case-sensitive key `Id`. A `Principals` entry is an internal user or service UUID. After signature and scope verification, each new authorization checks the current file. An unavailable, invalid or oversized file denies authorization. The maximum size is 64 KiB. Workspace user lookup also denies revoked principals and mappings whose issuers have all been withdrawn. Removing a key affects tokens signed by that key. A user with an alternative verified link can still use a trusted issuer.

Use trusted parent directories and allow only the supervisor to replace either file. Stage a new pinned public key alongside the old key, then perform a controlled worker restart to load the pins. Confirm a synthetic or separately authorized session using the new key before switching the issuer. Atomically replace the revocation file to withdraw the old key, retaining every earlier withdrawal. Restoring an older or empty file restores its trust decisions. During disaster recovery verify the current withdrawal set before admitting traffic. A replacement takes effect for authorizations reading the new file. In-flight effects retain their separate lease, membership, cancellation and reconciliation contracts. With no revocation file configured, trust changes to the pinned issuer file take effect on controlled restart. The worker never fetches keys or sends token contents to issuers.

Database-backed workspace recovery also pins a current membership stream and its exact cutoff through the three membership/cutoff settings in the [recovery contract](deployment/recovery.md#reconcile-authority-before-restored-access). The recovered listener starts with effect fences closed and no bootstrap configuration.

For an isolated restore, set `CONFLUXOR_MANAGEMENT_RECOVERY_REVOCATIONS_SHA256` to the independently confirmed current withdrawal file digest and configure `RevocationFile` in the identity file. The management process verifies the exact file before serving. While that process runs, a missing, malformed or rolled-back withdrawal floor denies identity authorization. An updated withdrawal file must include the original recovered floor. Restart in the recovery profile with a fresh authoritative digest when qualifying a new cutoff. [Isolated recovery procedure](deployment/recovery.md#reconcile-authority-before-restored-access)

A named team workspace requires workspace management, a compatible durable
database and the activated installation grant `installation.workspaces.create`
for a linked human. The issuer also supplies `platform:workspaces:create`.
Apply migration 30 or 1030 for the selected database lineage before enabling
the route. [Team workspace configuration](frontend/v06.1/team-workspace-creation.md)

Team provider-read delegation requires the provider eligibility catalog and
migrations 31 or 1031. The issuing Administrator needs
`workspace:delegations:manage` in addition to the current exact-workspace
installation provider management grant and scopes. Grant recipients use
`workspace:providers:read` and `workspace:read` for the narrower policy view.
[Delegation configuration](frontend/v06.1/workspace-provider-delegations.md)

## Personal local configuration target

[ADR 0049](adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md) requires a protected account-backed session path in the personal installation. The issuer settings below apply to the managed deployment. Account-backed access must preserve the exact listener and database TLS policy, independent credential custody and current effect authorization. The legacy plaintext loopback rehearsal profile does not qualify for corrected personal acceptance. The corrected settings and installed commands remain pending.

## Workspace identity draft

Set `CONFLUXOR_MANAGEMENT_WORKSPACES=enabled` with the CORE identity file and
portable clarification database profile. Each configured Cognito and Auth0
issuer requires a `Clients` array with the trusted public or confidential
application IDs. The resource and scopes remain specific to the shared API.
Role and membership changes use the scoped management routes. See the
[operator bootstrap, routes and client policy](implementation/milestone-t01.md).

## Work sources (T02 draft)

On macOS, an installation using compatible HTTPS work sources can explicitly set
`CONFLUXOR_MANAGEMENT_WORK_SOURCE_TLS_BACKEND=platform` before Worker startup.
The named macOS managed-profile launcher accepts the same selector as
`"WORK_SOURCE_TLS_BACKEND": "platform"` in its pinned `managed.json`
when that file also selects at least one work source.
This selects the alternate .NET platform TLS backend for that Worker process.
Use it if Network.framework stalls while a guarded source socket write waits
for its verified PostgreSQL authorization check. The Worker rejects the
selection with no work-source configuration, on other platforms, or with
`hybrid-required`. Peer, hostname, pin, TLS floor and effect-time checks still
apply. A backend that cannot meet a configured transport minimum refuses the
connection. See [ADR 0044](adr/0044-macos-client-transport-initialization.md).

Set `CONFLUXOR_MANAGEMENT_WORK_SOURCES` to a JSON array in the optional
management worker profile. Enable T01 workspace management and use an atomic
storage adapter. The PostgreSQL path requires lineage migration 6 or 1006 as
appropriate. Leave the setting absent to keep the backlog routes disabled.
An explicitly empty array disables existing source registrations and keeps the
backlog routes available for administrator review.

Each entry supplies `kind` (`jira`, `github` or `synthetic`), `workspace`,
`connectionId`, `container`, `readers` and `freshnessMinutes` (1–60).
Workspace and connection are UUIDs. Readers are canonical principal UUIDs
explicitly authorised for the container by the operator. A Jira entry also
supplies the Atlassian cloud UUID as `cloud` and its site label as `site`.
Its container is the immutable numeric project ID. A GitHub entry supplies
`owner` and `repository`. Its container is the immutable numeric repository
ID. GitHub.com and Jira Cloud are the supplied network implementations. The
synthetic entry has two generated fixture pages with no upstream transport.

For a network entry, `credential` names a purpose-bound variable beginning
with `CONFLUXOR_WORK_SOURCE_TOKEN_`. Supply the service bearer at process launch
through the trusted supervisor and scope it to read the authorised project or
repository only. Each variable name binds to a single workspace, connection,
source kind and tenant (Atlassian cloud or GitHub owner). A connection may reuse
that reference for several authorized containers. Conflicting bindings fail
before the worker reads the credential. The server uses Atlassian OAuth access tokens and GitHub REST
read tokens. Rotation requires refreshing the injected runtime credential and
reconciling the affected container. Apply one authoritative profile across
management instances sharing the scheduler store. Allocate a new connection
ID if the configured binding changes.

For an opted-in GitHub issue-label trigger, set
`CONFLUXOR_MANAGEMENT_GITHUB_TRIGGER_FILE` to an absolute protected policy
file and `CONFLUXOR_MANAGEMENT_GITHUB_TRIGGER_SHA256` to its exact digest.
Version 1 binds one trigger UUID, workspace, connection, numeric
`repositoryId`, canonical `repository` name, execution `principal`,
`syncPrincipal`, numeric `actorId` and GitHub login `actor`, numeric
`labelId` and `label` name, `project`, `profile`, `profileRevision` and
absolute `webhookSecret` path. The deployed secret file contains the
exact HMAC input bytes and requires private custody. The configured
sync principal needs existing work-source authority. The mapped
execution principal needs current task and project access, the exact
remote profile and its SCM grant, and the applicable inference and
funding authority. Use the existing HTTPS ingress for
`POST /api/v1/github/issues/{trigger}`. The worker accepts the signed
`issues` label event and verifies the current issue, label and
collaborator before scheduling. Ordinary GitHub and Jira sync and
manual admission remain available without an inbound trigger.

For disposable offline rehearsal, a pinned GitHub WorkSources fixture
may select one literal loopback HTTPS origin with
`CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_FILE` and
`CONFLUXOR_MANAGEMENT_WORK_SOURCE_FIXTURE_SHA256`. Its version 1 policy
provides the `origin`, `certificatePath` and exact
`certificateSha256`. The fixture requires compatible HTTPS and the
disposable test database. The certificate must authenticate the
logical GitHub endpoint. WorkSources retains the existing per-write
authority fence and sends traffic only to the selected loopback socket
in this profile.

Backlog reads use `workspace:read` and the routes
`GET /api/v1/workspaces/{workspace}/backlog` and
`GET /api/v1/workspaces/{workspace}/backlog/{task}`. List accepts `limit` and
`after` using the last returned task ID. Administrative routes use
`workspace:admin` and require an active administrator role. The base route
`/api/v1/workspaces/{workspace}/work-sources/{connection}` takes
`container` as a query parameter. GET returns sync status and version.
POST to `/sync` imports one page and can take `reconcile=true` to begin a
full inventory. PUT to `/mapping` takes `account`, `version` and optionally
`verifiedPrincipal`. Omitting the principal revokes the mapping. GET
`/history` reads the container's audit history. PUT
`/backlog/{task}/assignment` under the workspace takes the current `revision`
with optional `owner` and `delegatePrincipal`. Omitting both clears the
local assignment. Administrative mutations use query parameters and an
empty request body. The engineer CLI sends the same request with
`task assign TASK REVISION OWNER [DELEGATE]`, or `task assign TASK REVISION none`
to clear it. `REVISION` is the backlog item's `version:mappingVersion` revision.

[T02 implementation and integration checks](implementation/milestone-t02.md)

### Draft T03 workspace allowances

The existing workspace management profile exposes scoped credit administration
once the additive T03 migration is present. Explicit pilot enrolment activates
the workspace allowance programme. Administrators can override the initial
USD 50 limit, adjust unreserved allowance and set a cumulative hard ceiling.
Trusted application composition supplies the versioned per-attempt quote
through governed scheduling. See the [T03 contract and gates](implementation/milestone-t03.md).

## T04 Build backend configuration

The management host can opt into an engine-owned workflow composition.
Select Docker through `BuildBackendConfiguration` or explicitly disable
Build. Configure a trusted absolute CLI path, local Unix socket, isolated
CLI config directory, already available digest-pinned check image and
named check commands. Leave containment approval unset until the exact
host and image pass independent acceptance. Engine hosting and model
provider selection are independent of the Build backend. [T04 draft](implementation/milestone-t04.md)

## T05 publisher isolation

The publisher remains opt-in through trusted host composition with a repository-scoped
credential, engine-owned object source and explicit reviewer grants. Source Git config
is ignored; only direct loose/packed review refs are supported. No private V1 development
profile setting can enable product publication or bypass exact approval. See
[T05 acceptance and recovery limits](verification/t05-acceptance.md).

## Optional T06 clients (scoped local acceptance)

`CONFLUXOR_MANAGEMENT_PORTAL` selects `operations` (existing default), `team`, or
`disabled`. Disabled omits every bundled web route while preserving management APIs.
Team requires workspace management and an absolute `CONFLUXOR_MANAGEMENT_TEAM_PORTAL_FILE`
path. Its public JSON registration has `issuer`, `discovery`, `authorizationEndpoint`,
`tokenEndpoint`, `clientId`, `redirectUri`, `resourceParameter`, `resource`, and `scope`.
No secret belongs in this file. Endpoints must use HTTPS; issuer/discovery authority
must agree; the redirect must be the management origin's `/team/callback`. The portal
opens at `/team`. Startup denies unknown profiles or missing required configuration.

The existing native host still binds verified HTTPS to `127.0.0.1`; this option does
not introduce a remotely accepted listener or bypass its TLS/private-key checks.
Issuer CORS, approved callback/client/resource registration and tenant sign-in need
independent deployment acceptance. The CSP permits only the configured discovery and
token origins for issuer requests. Tokens remain in tab memory; closing/signing out
clears them. No browser or CLI vendor credentials, direct database access or model
configuration exists. The [standalone CLI](../tools/ConfluxorCli/README.md) needs
only a public registration and the shared API; web assets are optional.

### Management console and readiness

The bundled console uses a separate registration from the optional team
portal. Give the installed management process a trusted absolute
`CONFLUXOR_MANAGEMENT_CONSOLE_ASSETS` directory. For managed workspaces, set
`CONFLUXOR_MANAGEMENT_CONSOLE_REGISTRATION` to the public issuer client
registration. The callback must match the configured management origin
followed by `/console/callback`. A separately permitted owner session can
use `CONFLUXOR_MANAGEMENT_CONSOLE_OWNER_REGISTRATION`. When a deployment
has an approved public origin, `CONFLUXOR_MANAGEMENT_CONSOLE_PUBLIC_ORIGIN`
sets the origin for those matching checks. It does not open a public listener.
The `disabled` portal profile omits the bundled console. Do not put client
secrets or provider credentials into these public registrations.

Start the configured engineering service using the installed Worker's
`manage` entry point. A heartbeat or the diagnostic queue alone does not
establish engineering readiness. The installed Worker `ready` operation
checks the loopback HTTPS readiness endpoint with the configured trust
policy. Use `/console/` to check the browser UI. A readiness response can
have an empty body. Passing readiness does not exercise membership or an
engineering request. Before ordinary admission check the expected workspace
visibility using the selected user's CLI or console session.

For a remote host, provision the service's own PostgreSQL, TLS identity and
credentials, retain the reviewed source link and workload isolation, and
qualify the exact client/issuer path. A client can disconnect while server
work continues. The remote path must acquire the approved repository and its
exact revision independently. Workstation paths or snapshots are not the
remote source authority. [Portable hosting](deployment/portable-hosting.md)
· [Recovery](deployment/recovery.md)

### Private HTTPS issuer trust for the CLI

The managed CLI uses platform TLS trust by default. When an operator selects a
private issuer CA, supply one public CA certificate in a bounded PEM file at an
absolute path under trusted custody. For example:

```sh
confluxor issuer-check /approved/client-registration.json --issuer-ca /approved/issuer-ca.pem
confluxor login /approved/client-registration.json --issuer-ca /approved/issuer-ca.pem
```

`issuer-check` verifies HTTPS discovery and the pinned issuer, authorization
endpoint, token endpoint and S256 support without starting a browser or signing
in. The private CA applies only to the CLI's discovery GET and token POST.
The issuer, discovery, authorization and token endpoints must share the exact
HTTPS authority, including its port. These requests reject redirects and
custom host overrides. TLS still checks server name, chain, validity and
server authentication. The private CA does not alter the existing .NET issuer
client's revocation mode or install trust into the operating system.

The CLI's separate `--loopback-ca` option applies only to the management API.
The browser must independently trust the issuer and, for a portal session, the
management HTTPS origin. The portal uses browser TLS for discovery and code
exchange. Its public registration does not accept a CLI CA file. Managed CLI
and portal sessions keep only the short-lived access token and require a fresh
sign-in when it expires. Neither client refreshes tokens.

## Optional T08 reporting

`CONFLUXOR_MANAGEMENT_REPORTING_FILE` selects a bounded absolute public JSON file;
absence disables reporting without changing execution or pause/ask behavior. Durable
workspace persistence and migrations 10/1010 are required. Configure notice, audience,
retention, verified human/synthetic classification and separate aggregate/named/review/
correction/export grants. No admin role implicitly grants named outcome reporting.
A reviewed attempt-to-regime mapping supplies only otherwise missing identity, never
token totals. [Complete schema/example, scopes and disclosure policy](../deploy/reporting/README.md).

### V02 stock engineering catalog

Use `CONFLUXOR_MANAGEMENT_ENGINEERING_FILE` with workspace management and the existing identity and PostgreSQL settings. Pair the offline rehearsal with `CONFLUXOR_MANAGEMENT_CLARIFICATION_DB=portable-test-loopback`. This fixes the database and login purpose to portable TestRuntime and the host to 127.0.0.1. The subscription-first profile uses the existing verified-TLS portable profile; missing execution guarantees prevent acquisition. Configure only trusted server-side values as described in the [engineering profile](../deploy/engineering/README.md).

### V03 engineering routes

The management workflow catalog binds run and stage grants to route qualifications. It can compare exact deployments and limit the worker polling pool with `CONFLUXOR_MANAGEMENT_ENGINEERING_WORKERS`. Model and shared runtime ceilings apply at atomic lease acquisition. Context sources require separate document and recipient grants. [Configuration examples and route bounds](../deploy/engineering/README.md#v03-engineering-profiles)

### V08 local engineering source and Build

For the Mac owner profile, use the [pinned personal managed configuration](deployment/personal-managed-engineering.md) to opt into the existing remote source and draft paths.

Private loopback can enable the local source policy and artifact
directories through `CONFLUXOR_MANAGEMENT_LOCAL_SOURCE_POLICY_DIR` and
`CONFLUXOR_MANAGEMENT_LOCAL_SOURCE_ARTIFACT_DIR`. The enrolled code
profile binds the exact source policy and the exact execution policy.
A local Git policy declares its authorized tracked paths separately
from explicitly selected untracked paths. Creations and rename
destinations require verified absence in the sealed source.

The pinned local Build file can hold one policy or an inventory of
exact per-workspace policy files. Policies for the same Docker engine
share its ownership directory. Choose an existing pinned image and
protected check bodies for controlled multi-file work. This path uses
the offline rehearsal recipient and zero-dollar local funding.
[Local source and Build settings](implementation/milestone-v08.md#stock-local-build-path)

Set `CONFLUXOR_MANAGEMENT_REMOTE_SOURCE_POLICY_DIR` to opt in to
authorized remote GitHub source. The Worker uses the configured
`CONFLUXOR_MANAGEMENT_LOCAL_SOURCE_ARTIFACT_DIR` for shared protected
baseline custody. When local and remote capture are enabled together,
the two policy settings must point to the same protected policy
directory and the host remains private loopback. A remote-only
host can use its existing authorized management ingress. Bind distinct
read credentials, their expiry, the enrolled Confluxor principal and
GitHub actor, the numeric repository identity, and an exact branch and
commit before acquisition.
Remote Build requires the current verification recovery schema.
For draft delivery, set `remoteBuildsOnly` in the independently pinned
publication selection and configure its Git HTTPS transport. The
selected reviewer and numeric repository target must also match the
authorized remote source policy. Git and API publication credentials
are separate from the acquisition configuration. The existing
publication toggle and explicit manifest approval still apply.

The stock offline rehearsal fixture can exercise the same pinned
publication selection on disposable loopback test storage. Its
optional `fixture` selects one literal loopback HTTPS origin, an exact
certificate file and its SHA-256 digest. Git also requires the
certified peer key pin. Only the offline test catalog accepts this
selection. Publication credentials retain their own custody.

[Remote source policy and verification](implementation/milestone-v08.md#managed-remote-source-acquisition)

## V04 management observability

Set `CONFLUXOR_MANAGEMENT_OBSERVABILITY_FILE` to a private absolute JSON profile. Both reference profiles ship with export disabled. [Settings, retention and destination grants](../deploy/observability/README.md)

Deployments can optionally enroll immutable sampling variants with an exact profile inventory digest. The default file remains deployment-owned. Managed selection takes effect on Worker restart. [Telemetry profile enrollment](frontend/v06.1/telemetry-profiles.md)

### Protected Docker check for generated Build

A generated Build catalog may select an optional `dockerExecutableBuild`
configuration. It uses the existing Docker backend with a digest-pinned
image, one protected Python command, configured engine and socket, and
a private ownership directory. The declarative check and independent
review still apply. When the same engine also serves source-bound
Build, both configurations must share its verified custody scope.
Choose one supplemental executable backend per catalog. The default
catalog leaves this option absent.

### Windows executable Build policy

The Windows stock engineering catalog accepts optional `windowsExecutableBuild` for the existing Build path. It requires the declarative check, reviewed Hyper-V deployment, exact guest policy, private NTFS SSH inputs and pinned peer. Opt-in is independent of provider, authentication and funding. The catalog's profile and the rest of the desktop/macOS defaults are unchanged. [Configuration and native prerequisites](deployment/windows-native-qualification.md#isolated-executable-build)

## AWS Bedrock setup host configuration (optional)

`BedrockHostConfiguration` (`src/Confluxor.Worker/Management/BedrockHostConfiguration.cs`)
loads optional AWS Bedrock readiness, preflight, staging, and renewal host
settings at Worker startup. Leaving every variable below unset keeps Bedrock
host setup disabled without affecting non-AWS providers. Select exactly one
mode: a pinned JSON setup file or explicit environment variables.

| Mode | Environment variable | Value |
| --- | --- | --- |
| Pinned file | `CONFLUXOR_MANAGEMENT_BEDROCK_SETUP_FILE` | Normalized absolute path to the JSON setup document (maximum 16,384 bytes). |
| Pinned file | `CONFLUXOR_MANAGEMENT_BEDROCK_SETUP_SHA256` | Exact 64-character hexadecimal SHA-256 digest of the setup file bytes. |
| Environment | `CONFLUXOR_MANAGEMENT_BEDROCK_SENDER_DIR` | Normalized absolute path to the sender custody directory. |
| Environment | `CONFLUXOR_MANAGEMENT_BEDROCK_STAGING_DIR` | Normalized absolute path to the credential staging directory. |
| Environment | `CONFLUXOR_MANAGEMENT_BEDROCK_PERMIT_LEDGER_DIR` | Normalized absolute path to the separate permit ledger directory. |
| Environment | `CONFLUXOR_MANAGEMENT_BEDROCK_ACCOUNT_ID` | Expected 12-digit AWS account ID. |
| Environment | `CONFLUXOR_MANAGEMENT_BEDROCK_SENDER_ROLE_ARN` | Expected STS assumed-role ARN for the sender in the configured account. |
| Environment | `CONFLUXOR_MANAGEMENT_BEDROCK_RECONCILER_ROLE_ARN` | Expected distinct STS assumed-role ARN for the reconciler in the configured account. |
| Environment | `CONFLUXOR_MANAGEMENT_BEDROCK_PERMIT_KEY_FILE` | Normalized absolute path to the P-256 ES256 permit-authority public key (SPKI DER). |
| Environment | `CONFLUXOR_MANAGEMENT_BEDROCK_RECONCILER_KEY_FILE` | Normalized absolute path to the P-256 ES256 reconciler public key (SPKI DER). |
| Environment (optional) | `CONFLUXOR_MANAGEMENT_BEDROCK_RENEWAL_WINDOW_SECONDS` | Optional proactive renewal window in seconds (`60`–`43200`). |
| Sender-routed (env) | `CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_ENDPOINT` | Loopback HTTPS origin (`https://localhost:<port>/`) of the dedicated `SenderUid` metered receiver. |
| Sender-routed (env) | `CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_CERT_SHA256` | Exact 64-character SHA-256 hex digest of the metered receiver TLS leaf certificate. |
| Sender-routed (env) | `CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_CA_FILE` | Normalized absolute path to the public PEM root CA authenticating the receiver certificate. |
| Sender-routed (env) | `CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_TOKEN_FILE` | Normalized absolute path to the Worker-owned `0600` bearer token matching sender `control-token.sha256` (distinct from `handoff-token.sha256`). |

In sender-routed mode (used under separate Worker and sender UIDs), supply
`senderControlEndpoint`, `senderControlCertificateSha256`,
`senderControlRootCaPath`, and `senderControlTokenPath` in the pinned setup
JSON file (or the four `CONFLUXOR_MANAGEMENT_BEDROCK_CONTROL_*` environment
variables) alongside `expectedAccountId`, `expectedSenderRoleArn`, and
`expectedReconcilerRoleArn`, and **omit** `senderDirectory`,
`stagingDirectory`, and `permitLedgerDirectory`. The Worker never opens
sender custody directories or AWS credentials; it forwards readiness, preflight,
staging, and renewal requests to the `SenderUid` receiver over loopback TLS 1.3
using the dedicated control bearer.

In a named macOS personal managed profile (`engineering/managed.json`), supply
both `BEDROCK_SETUP_FILE` (a relative path contained inside `engineering/`) and
`BEDROCK_SETUP_SHA256` (exact lowercase 64-hex SHA-256 digest); supplying only
one fails closed. After rotating `bedrock-sender.json` / `configuration.json`,
separate the sender and qualifier accounts (matching
[qualified-inference-gateway.md](deployment/qualified-inference-gateway.md)):

- Sender account: `Confluxor.Worker provider-stage-bedrock-sender <sender-dir> <staging-dir> <ledger-dir>` (reads bounded STS JSON from private stdin)
- Sender account: `Confluxor.Worker provider-activate-bedrock-sender <sender-dir> <staging-dir> <ledger-dir> <expected-config-sha256> <account-id> <sender-role-arn>`
- Qualifier account (no access to `SenderDirectory`, `bedrock-sender.json`, or `permit-authority.pkcs8`): `Confluxor.Worker provider-requalify-bedrock-gateway <config-copy> <qual-der> <signing-key-pkcs8> <prior-qual-json> <output-qual-json> <expected-prior-config-sha256> <expected-next-config-sha256> <expected-sender-role-arn> [--validity-seconds N] [--sts-expires-at ISO8601]` (caps `StatusExpiresAt` at `--sts-expires-at` when passed or at the prior qualification's `StatusExpiresAt` when omitted, failing closed if expired or within 30 seconds)
- Sender account (validates active STS expiration, refuses `StatusExpiresAt > stsExpiration`, and validates `native-receiver.json` before publishing `qualification.json` for both initial qualification and requalification): `Confluxor.Worker provider-apply-bedrock-qualification <sender-dir> <new-qual-json> [--update-receiver-settings]`

Startup fails closed if pinned-file and environment-variable modes are mixed,
if sender-routed control settings are mixed with local custody directories, if
any required variable is missing, if the file is missing, symlinked, oversized,
malformed, or does not match its SHA-256 pin, if local sender, staging, and
permit ledger directories overlap, if account or role ARNs are invalid or
non-distinct, if `proactiveRenewalWindowSeconds` is outside `60`–`43200`, or
if the configured account, endpoint, certificate pin, or public keys disagree
with the qualified Bedrock gateway. Offline checks cover configuration
validation and stubbed flows only; live AWS acceptance remains open under
Issue #49.
