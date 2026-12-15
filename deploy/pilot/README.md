# Private pilot package — review and offline rehearsal only

This package is a reproducible **public configuration and review plan**, not an
EC2 provisioning tool. No command here creates infrastructure, loads credentials,
contacts an issuer/provider, performs inference or publishes a pull request.
The shipped profiles fail deployment readiness deliberately. They describe the
controls and unresolved evidence that a later authorized target deployment needs.

| Profile | Intended target | Optional clients | Current evidence boundary |
| --- | --- | --- | --- |
| `api.json` | EC2 Linux ARM64, standalone API | CLI; portal omitted | Validated plan only; no EC2 deployment |
| `team.json` | Same API with team pages | Portal and separately installed CLI | Local T06 synthetic browser/API acceptance; no live issuer |
| `local-rehearsal.json` | Disposable local synthetic collaborators | Headless API/CLI | No paid provider or hosted publisher; see T07 rehearsal receipt |

The original subscription-first native macOS profile remains the project default.
EC2, GitHub and Bedrock are optional adapters. The planner does not introduce them
into Core, and the local profile uses synthetic adapters. No manifest is an
execution authorization.

## Validate and inspect

```sh
python3 -I -B scripts/pilot_plan.py check deploy/pilot/api.json
python3 -I -B scripts/pilot_plan.py plan deploy/pilot/team.json
python3 -I -B scripts/pilot_plan.py require-ready deploy/pilot/local-rehearsal.json
python3 -I -B tests/independent/pilot/test_pilot_plan.py
```

`check` and `plan` return 0 for a structurally valid plan; malformed or unsafe
settings return 2. `require-ready` returns **3**, because implementation and live
acceptance gates remain open. All modes are read-only. There is no apply/provision
command. The output includes a deterministic canonical configuration digest,
explicit disabled runtime settings, ordered migration review and eleven named
human-owner gates. It prints no reference values or supplied error payloads.

Only the one specified public JSON file is read, bounded to 64 KiB. Unknown or
duplicate properties, invalid types, secret literals, shared service identities,
unsafe TLS, unconfined workers, automatic approval, enabled spending/dispatch,
public ingress and altered migration ordering are rejected. `ref:` values are
opaque logical references; the planner never expands files, environment, metadata,
URLs or a secret store. `sha256: null`, null AMI/model/region/price fields and refs
are **unresolved**, not deployment defaults. Filling pins does not verify their
provenance or clear the hard-coded implementation gates.

## Concrete runtime artifacts and host boundary

`management.service.in` supplies the actual existing framework-dependent entry
point `dotnet Confluxor.Worker.dll manage`, dedicated API identity, private state,
restart backoff, graceful stop and a loopback-only network boundary. Public settings
are in `management-public.env.example`; secret grant frames and TLS key must come
from a separately accepted supervisor. The API identity cannot access a Docker
socket or publisher credential. There is deliberately no install target and no
script installs, starts or enables the unit. Its two artifact placeholders must
be replaced only after independent binary/runtime digest verification.

The template is **not a job-worker unit**. The API, trusted job launcher, contained
workload, publisher, migrator, runtime database login, database owner, backup and
ingress identities must remain separate. A constrained workload gets exactly its
disposable workspace, no network, no service credentials and no metadata/daemon
access. The trusted launcher privilege boundary needs separate Linux evidence;
no systemd flags here substitute for containment tests. Linux systemd execution
has not been performed by this package. Directive meanings were checked against
[systemd execution documentation](https://www.freedesktop.org/software/systemd/man/latest/systemd.exec.html);
the chosen target distribution/version must support and verify them.

The current management service binds `https://127.0.0.1:8443` and checks that exact
Host. `workspace-public.env.example` shows the existing workspace API flags, but
requires accepted database/identity composition and credential injection. The
base template intentionally blocks remote database egress. A deployment-specific
allowlist is needed only after TLS/network verification. The stock Worker entry
point **does not compose a production engineering plan catalog**. No declaration
in these JSON files creates one. Likewise, there is no remotely deployable ingress
or external callback configuration: adding a reverse proxy does not automatically
make the host/origin policy compatible. These are named implementation gates.

Buildable artifacts, without starting services:

```sh
dotnet publish src/Confluxor.Worker/Confluxor.Worker.csproj -c Release --no-self-contained -o /tmp/confluxor-pilot/worker
dotnet pack tools/ConfluxorCli/ConfluxorCli.csproj -c Release -o /tmp/confluxor-pilot/packages
```

Use a reviewed .NET 10 ASP.NET runtime, matching OS/architecture, verified file
hashes and third-party notices. Package install remains project-local:

```sh
dotnet tool install Confluxor.Engineer.Cli --add-source /tmp/confluxor-pilot/packages --tool-path /tmp/confluxor-pilot/cli
/tmp/confluxor-pilot/cli/confluxor help
```

No cloud deployment command is supplied. Never point a rehearsal at production.

## Stop, drain and reconciliation

The shipped profiles explicitly set admission, dispatch and publication disabled.
The runtime controls are server-owned and stop-only for the current instance:

- Stop new work with `CONFLUXOR_MANAGEMENT_ADMISSION=disabled`. A deliberate drain
  keeps already-approved dispatch enabled while observing existing leases and
  reservations. Changing environment requires a reviewed restart; environment
  settings are not a live control API.
- Freeze external execution with `CONFLUXOR_MANAGEMENT_DISPATCH=disabled` and
  publication with `CONFLUXOR_MANAGEMENT_PUBLICATION=disabled`. Optional
  `CONFLUXOR_MANAGEMENT_DISABLED_PROVIDERS` identifies exact configured provider
  IDs. None of these controls grants approval, funds or containment.
- Preserve unresolved reservations and claims. A lost provider or publication
  response is not proof that nothing happened. Record the exact run/manifest,
  inspect read-only evidence and reconcile under current resource authority.
  Never delete a publication claim or automatically retry POST because no PR is
  visible. Recovery may require the existing T05 manual investigation procedure.
- Re-enabling requires a new instance with reviewed configuration and current
  product authority. A stopped worker cannot revoke an external effect already
  performed; verify checkpoints and remaining in-flight operations before backup.

## Backup, isolated restore and rollback recipe

This is a reviewable sequence, not an executable shell pipeline. Production
operations require separate authority. The database owner supplies an isolated
purpose-bound connection via a trusted PostgreSQL service/passfile or equivalent;
never place a password in arguments, this repository or diagnostic output.

1. Quiesce admission and external mutations, reconcile or explicitly mark uncertain
   effects, and record exact schema lineage, migration checksums, binary pins and
   workflow/question/approval/claim counts. Preserve immutable SQL bytes.
2. Under the backup identity, use PostgreSQL 17 `pg_dump --format=custom --file=...`
   for the selected isolated database. The output location must already be an
   encrypted private volume. Compression is **not encryption**. Transfer only to
   the reviewed encrypted backup destination with separate key access and retention.
   Record backup digest and key identifier; do not expose contents. A database dump
   excludes cluster roles: preserve/review the separate role and grant manifest.
3. Provision a **new isolated test database and separate identities**, never an
   existing database. Review the trusted dump, then `pg_restore --exit-on-error
   --single-transaction --dbname=...` into that isolated target. Do not use `--clean`
   or `--create` against an existing service. The exact role/grant mapping must be
   prepared and audited; defaults cannot be assumed equivalent.
4. Verify migration checksums, runtime SELECT/INSERT and denied operations,
   questions and decisions, ownership, deduplication, reservations, publication
   claims/receipts and current revocation after restore. Unknown external effects
   stay blocked. Verify storage restart and independently compare selected records.
5. Only the migrator identity may advance schema. Run existing lineage-specific
   migration validation before permitting the runtime identity. Ready/live endpoints
   are liveness evidence, not proof that all workflows or remote controls work.
6. For rollback, stop admission/mutations first. Return only to a verified compatible
   binary/configuration pin. Do not edit checksums or run an invented down migration.
   If schema compatibility is uncertain, restore a new isolated copy and obtain
   the reviewed recovery decision; retain the original evidence and branches.

The archive and restore behavior follows PostgreSQL 17
[pg_dump](https://www.postgresql.org/docs/17/app-pgdump.html) and
[pg_restore](https://www.postgresql.org/docs/17/app-pgrestore.html). These command
shapes are documentation, not executed backup acceptance. Encrypted live backup,
key recovery, retention enforcement, RPO/RTO and target supervision remain open.

## Scoped cloud and repository privilege review

| Identity | Proposed allowlist to bind before live use | Must not inherit |
| --- | --- | --- |
| API | Its own database runtime connection and identity metadata; approved work-source read adapter only | Publisher, migrator/owner, instance administration or model billing authority |
| Contained workload | Exact disposable workspace and bounded launcher protocol | EC2 metadata, instance credentials, Docker socket, host filesystem and network |
| Trusted inference service | Non-streaming `bedrock:InvokeModel` for the exact approved target **and project**, reviewed region and signed request path | Wildcard model/project resources, arbitrary region routing or publisher credential |
| Publisher | Repository-scoped Contents write for its new candidate ref and Pull requests write for explicit approved drafts; read identity/ref/PR reconciliation | Organization administration, unrelated repositories, branch overwrite, main push or merge |
| Migrator / owner | Separate purpose-bound schema and role operations during approved maintenance | General runtime use or shared application credentials |
| Backup | Selected database snapshot access and exact encrypted destination/key operations | Production restore, public bucket policies or broad key administration |

These are privilege requirements, not installed IAM/GitHub policies. The cloud
owner must bind actual resources and test positive **and negative** cases before
any role is usable. The current [Converse API contract](https://docs.aws.amazon.com/bedrock/latest/APIReference/API_runtime_Converse.html)
requires `bedrock:InvokeModel`; supported model/region/project selection and its
resource permissions are live gates, not inferred from a provider name. The
existing adapter's synthetic contract does not prove signing or entitlement.
A non-streaming adapter needs no streaming grant.

Set instance metadata tokens required and response hop limit 1 in the reviewed EC2
launch configuration, then verify both IPv4 and IPv6 metadata denial from the
workload. The [EC2 metadata settings](https://docs.aws.amazon.com/AWSEC2/latest/UserGuide/configuring-instance-metadata-options.html)
do not replace workload network confinement; hop limit 1 may intentionally prevent
container credential access. Do not raise the hop limit or expose shared instance
credentials merely to make a workload run. Separate trusted service credential
acquisition requires target-specific review and no client/workload delegation.

## Named live gates

The planner always reports owner roles and required evidence for production
composition, remote ingress, Linux worker containment, immutable artifacts,
identity, source/publication scope, network/IAM, model/price/usage, encrypted
backup/restore, operations and explicit live authority. Before any live trial,
assign real human owners without storing account IDs or credentials in public
configuration. Review repository/project allowlists, repository-scoped publisher
credentials, model/region capability and price, IAM resource restrictions, metadata
denial, IdP revocation and crypto, encrypted restore and one authorized disposable
draft. Each unrun gate stays open. No SLA, compliance or production readiness claim
is made from a passing plan validator or a synthetic rehearsal.

## Remote engineer and recovery topology

The review plan places the management listener behind private ingress. The worker's trusted scheduling and management functions share the installed service where configured. Keep user job processes outside its service identity. The engineer CLI runs on a separate client and needs the management origin, IdP registration and workspace authority. The portal is optional.

```mermaid
flowchart LR
    Engineer[Engineer CLI or portal] -->|Private HTTPS| Ingress[Private ingress]
    Engineer -->|Authorization code and PKCE| Issuer[Identity provider]
    Ingress -->|Verified loopback HTTPS| API[Management API and scheduler]
    API -->|Issuer validation| Issuer
    API -->|Purpose-bound runtime login| DB[(PostgreSQL)]
    Migrator[Maintenance-only migrator] -->|Separate login| DB
    API --> Launcher[Trusted job launcher]
    Launcher --> Job[Network-isolated job workspace]
    DB -->|Quiesced dump| Backup[Backup identity with recipient certificate]
    Assets[Candidate artifacts] --> Backup
    Backup --> Vault[(Restricted encrypted archive)]
    Vault --> Recovery[Isolated recovery identity]
    Custodian[Independent key custodian] --> Recovery
```

Keep ingress private to the authorized engineer network. Qualify remote API calls with a real hostname and a trusted issuer, valid certificate chain and hostname checks on every TLS hop. The proxy must discard caller-supplied forwarding identities. Restrict database ingress to the authorized service, migration and maintenance identities' network paths. Remote PostgreSQL requires VerifyFull and server-required SCRAM. Prove that a job on the same host cannot reach PostgreSQL, metadata, mounted secrets, the launcher socket or the archive authority. The shipped loopback-only unit needs a scoped network policy for any accepted remote database or issuer. Giving all service processes the host instance profile would defeat identity separation.

For secret injection from AWS, allow the trusted delivery identity to retrieve only the named purpose-specific secret. Where encryption uses a customer-managed KMS key, scope decryption to that key and service use. Keep migration, recovery and publisher credentials off the management identity. Use private service-owned files or supervised stdin frames according to the component's supported backend. Use IAM or SSH access for designated host administration only. The independently installed engineer CLI authenticates to Confluxor through its normal registration and HTTPS origin. Session Manager port forwarding may provide a private transport under scoped operator authority. Its SSH and port-forwarded sessions do not record application payloads, so product authorization and governance journaling remain required. [AWS secret policies](https://docs.aws.amazon.com/secretsmanager/latest/userguide/auth-and-access_iam-policies.html) · [AWS session connections](https://docs.aws.amazon.com/systems-manager/latest/userguide/session-manager-working-with-sessions-start.html) · [CLI configuration](../../tools/ConfluxorCli/README.md)

Probe both `/health/live` and `/health/ready` through the private TLS origin. Exercise authenticated API calls from the engineer machine independently of health probes. During maintenance, suspend admission, reconcile in-flight effects, drain or explicitly hold outstanding questions, stop dispatch/publication and quiesce writes for the backup cutoff. Verify an encrypted restore to a fresh isolated environment under new login credentials. Re-enable admission following catalog, role, grant, membership and receipt checks. Artifact rollback requires a known compatible schema. The owner sets operational RPO/RTO after rehearsal. EC2 platform verification with synthetic collaborators is separate from V08.2 hosted acceptance. [Recovery procedure](../../docs/deployment/recovery.md)

The macOS [launchd template](management.launchd.plist.in) uses the same framework-dependent Worker entry point for ARM64 and Intel x64. Substitute the approved absolute .NET path and artifact digest. The host owner must separately provision the unprivileged service account, its mode-0700 state directory and the service-scoped runtime grant/key files before registration. Ensure the management account cannot replace the plist, its executable or trust settings. The template starts with admission, dispatch and publication disabled. Its XML can be verified with `plutil -lint deploy/pilot/management.launchd.plist.in` without registering or starting a daemon. Native target testing must exercise the actual service session, restart, state ownership and revocation after credential rotation. The reference host's interactive Keychain cannot establish unattended access for the service account.

The installed macOS Worker carries outbound TLS startup configuration in its published artifact. For a recovered Worker, configure the supervisor-verified current withdrawal digest before reopening access. [Transport decision](../../docs/adr/0044-macos-client-transport-initialization.md) · [Recovery authority](../../docs/deployment/recovery.md#reconcile-authority-before-restored-access)

### macOS launchd sessions

Use [management.launch-agent.plist.in](management.launch-agent.plist.in) for user-owned agent deployments. Render `@LAUNCHD_SESSION_TYPE@` as `Aqua` for `gui/<uid>` or `Background` for `user/<uid>`. Use absolute trusted runtime, state, trust and artifact paths and keep the existing PEM and framed-grant permissions. Use an account-owned private working configuration and validate the rendered plist with `plutil -lint`. The agent inherits the named user session. Background can register where the default user bootstrap refuses. A normal interactive login can still exist while the Background session runs.

Use [management.launchd.plist.in](management.launchd.plist.in) for the `system` domain under the separately provisioned restricted identity. Its `ProcessType` selects a resource class. Authentic pre-login evidence requires a separately authorized boot with independent timing and TLS readiness observation before any GUI login. The disposable [reference Mac lifecycle](../../docs/verification/v06-batch2-continuation.md#reference-mac) leaves system registration, boot and login unchanged. [Apple launchd job guidance](https://developer.apple.com/library/archive/documentation/MacOSX/Conceptual/BPSystemStartup/Chapters/CreatingLaunchdJobs.html)

## Staged Linux ARM64 runtime selection

The separately authorized installer can verify the existing runtime archive
and activate or restore its content-addressed release while the selected
Confluxor systemd unit is already inactive and masked. It does not fetch
artifacts, start or enable a service, install packages system-wide, or run a
database migration. Keep the reviewed release tree separate from runtime
state, configuration and service secrets.

The reviewed unit must reference the release root's absolute current pointer
as WorkingDirectory and its self-contained Confluxor.Worker apphost in
ExecStart with the manage argument. Generate and independently review that
unit before commissioning it. The selector verifies the approved unit bytes
and current mask/process observation. The unit file is never written by the
selector. The approved target identity is the SHA-256 of the native host's
machine-id file. Treat this as target selection evidence, not provider or
operator authentication.

Supply one owner-approved operation JSON file and its independently retained
SHA-256. Bind the operation UUID, target hash, unit and unit digest, UTC expiry,
activate or rollback action, from and to release manifests, and the digest of
an independent drain readback. Each release identity contains sha256,
manifestSha256, sourceRevision and version from the existing runtime artifact.
Only an explicitly reviewed first install has a null fromRelease. The drain
readback binds operation, target, unit, currentReleaseSha256 and observedUtc
to the current service and requires zero active leases and uncertain effects,
the three admission/dispatch/publication controls disabled, and an independently
established schema compatibility decision. Obtain the scheduler and effect
evidence from the actual application state. The simple check queue count is
insufficient to establish a drained engineering scheduler. Do not use a
generic unbound receipt or prepare facts solely to satisfy the JSON shape.

Invoke install-staged-runtime.py with the reviewed physical release root,
local runtime archive, approval file, approved SHA-256, reviewed unit and
drain readback file. The selector rechecks the stopped/masked unit immediately
before changing and after reading back the pointer. Keep service ownership
exclusive during the operation. Each operation UUID is claimed once in the
release root before selection. The previous release is retained. An
independently approved rollback supplies that exact old archive, with the
failed release as the expected current release. On exit 2 reconcile the
actual pointer, operation receipt and unit state. An already claimed UUID
requires a new reviewed operation. Exercise authenticated HTTPS readiness and
recovery in an isolated Linux rehearsal. For live commissioning, repeat the
approved readiness procedure before permitting admission.
