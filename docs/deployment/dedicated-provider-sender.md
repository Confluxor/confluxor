# Dedicated provider sender

The POSIX Worker binary includes a one-operation sender entry point for a
separately configured service identity. Routing and deployment qualification
remain open. The ordinary Worker does not gain access to sender credentials
or authority to create sender permits.

```sh
Confluxor.Worker provider-send "$SENDER_CONFIGURATION_DIRECTORY" < "$SIGNED_DISPATCH_FRAME"
```

The command reads at most one bounded frame from standard input. It takes
the verification key and credential paths from the sender-only
configuration directory. The distinct Worker and sender identities are
pinned in that configuration. The sender checks file ownership, restrictive
modes and macOS ACLs, validates the signed exact dispatch and reservation
binding, and refuses payload, deadline and recipient changes. The
configuration requires TLS 1.3 or an explicitly qualified hybrid transport.
Current machine trust and actual peer compatibility remain separate
deployment predicates.

## Personal macOS receivers

The personal ChatGPT receiver can validate a separately signed
`provider-managed-personal` qualification. It binds the reviewed model
revision and dedicated loopback transport to the enrolled personal installation.
The qualification carries no entitlement window. The receiver uses the same
scoped grant, expiry and configuration checks. In an enrolled, pinned personal
profile the Worker can admit the exact route and still requires its committed
dispatch and mounted receiver credentials before contact. The provider applies
its app limits. The product keeps its compute limits and records measured
usage separately from unknown credit consumption. The run graph uses the
one-use dispatch ID as the product request identity. It reads input usage
from the completed execution record for that exact request, and checks the
returned output usage against the durable scheduler record. A rate-limited
review provides no reviewed export. Installed receiver verification remains
open.

An account-backed macOS installation can select dedicated receiver jobs in
its pinned `engineering/selection.json`. The optional `personalSenders`
object maps `metered` and `subscription` to the SHA-256 of each enabled
receiver's `native-receiver.json`, under `engineering/senders/<kind>/`
inside the profile. Each selected receiver requires matching
`personalInstallation` objects in its sender configuration and receiver
settings. Each object carries `deployment` (the installation UUID) and
`profile` (the local profile name, omitted for the unnamed installation).
The receiver checks the local marker, current non-root UID, settings pin,
loopback database address and committed handoff. The sender rechecks the
installation before upstream contact.

The local Host checks selected receivers before starting services. User
launchd starts PostgreSQL, then the sender jobs, then the management
Worker. Stop unloads the Worker and profile's senders before shutting down
PostgreSQL. Managed receiver and standalone sender commands require
distinct OS identities. Native ingress, signed permits, scoped database
roles, qualification and funding still govern personal calls. Unrestricted
applications running as the same macOS user can read or alter the account's
files and interfere with its processes. Keep contained workloads outside
the trusted account's credential and IPC boundary.

A stopped personal subscription sender can rebind from its disabled
qualification using the exact pinned quarantine records. Completed jobs
with a confirmed terminal settlement record and no remaining resource holds
do not count as unresolved. The rebind preserves their usage and evidence.
Additional unresolved jobs, missing or mismatched pins, and altered
reservations prevent a rebind. This check does not claim settlement of
subscription credits, which the provider manages independently.

`Confluxor.Worker provider-check-registered-model DIRECTORY PROVIDER MODEL`
checks the configured model using the existing registered app credential.
It reads the current grant without signing in, refreshing it or invoking
inference. The result is model visibility for that grant at read time.
Credit authority and live qualification require independent evidence.

## Permit custody and settlement

For a personal provider-managed subscription dispatch, the durable checkpoint
carries the policy beside the provider binding. The scoped PostgreSQL function
checks the existing binding fields, and the receiver reconstructs and checks the
full binding, including the policy. This uses the existing database schema.

A sender's native preflight and dispatch both reject a permit ledger inside
or above its configuration directory. Keep the ledger in a separate private
directory so restoring configuration cannot restore an earlier claim state.

A signed configuration digest pins the separate original permit ledger's
location and identity. Keep that ledger outside configuration restore, retain
all claims, and deny activation after rollback until the authoritative
original claims and outstanding reservations have been reconciled. The sender
does not grant rollback of its ledger or guarantee detection of privileged
in-place deletion. Qualification requires a sole writer and deployed egress
and custody isolation. The process-level fixture does not establish service
credentials, current scheduler authority or cloud IAM policy.

For the approved subscription route, the local word and serialized-byte
limits apply to the exact upstream request. Workspace overrides can tighten
both limits. Previously enrolled legacy routes can require their signed
full-input framing proof. For Bedrock, the exact private counter and sender credentials must be matched to
independently verified distinct AWS role identities in the tariff's account.
The configured identity and digest are trusted evidence inputs. The sender
does not perform implicit STS discovery or resolve commercial billing.
CountTokens and Converse use distinct credentials and consume separate
one-use claims.

A successful command is an execution observation. For Bedrock it does not
return an authoritative debit. Keep original exposure held until the
reconciler has authoritative financial evidence. Do not retry from a new
dispatch after an ambiguous effect. No production setup or live call is
authorized by this guide. [Preventive authority](../adr/0050-provider-control-boundary-for-bounded-live-inference.md)

## Personal qualification recovery

The named personal installation can pin the original qualification quarantine
and up to two additional incident records in its engineering selection. Every record binds
the same installed provider and owner to distinct durable dispatches. The
scheduler checks every record against their original leases and reservations.
Only expired local concurrency occupancy is isolated. Original claims, token
reservations, financial records and usage uncertainty remain available for
reconciliation. A changed pin, mismatched dispatch or unexpired lease refuses
isolation.

For subscription response failures, use the dispatch identifier and bounded
classification from the sender log. It distinguishes HTTP rejection, media,
stream framing or completion, response identity, usage and output validation.
The dedicated sender supplies the verified dispatch identity for this diagnostic and requests the streaming media type. The log does not contain response bodies or credential material. Attribute usage
only after validating the completed response and model. Retain unresolved
reservations while the provider outcome or usage remains unknown.

For a closed named installation with the exact quarantine records selected,
the supported disabled-sender rebind can pin a renewed qualification. Under
the scheduler lock it checks the original operation, dispatch, lease,
workspace, principal, qualification and reservation digest for every record.
Any other provider history, changed reservation or unexpired lease denies
this transition. The command updates the disabled sender binding only.

### Narrowing the personal route output limit

With the named installation stopped and a pinned closed subscription selection,
use the installed host:

```sh
ConfluxorHost local --profile NAME narrow-personal-subscription-output CONFIGURATION_SHA256 OUTPUT_TOKENS --closed-sha256 SELECTION_SHA256
```

The new limit must be smaller than the configured limit. The command keeps
the account, model and permit ledger, and fences the new configuration under
the existing activation protocol. Repeat an interrupted change with the
original digest and the same limit. Obtain a new catalogue observation and
rebind the disabled sender to it before starting the updated closed selection.
Original reservations retain their original limits and dispatch qualifications.
The provider-managed subscription adapter still validates returned usage locally.

## Subscription credential activation

Enroll the stable account binding in the sender configuration as
`subscriptionGrantBindingSha256`. It is the uppercase SHA-256 of the
UTF-8 JSON array of the registered provider, model, host ID, issued client ID
and account subject, in that order, encoded using the Worker JSON defaults.
The deployment authority verifies that binding against the approved account
inside private custody. The ordinary Worker requires only the activated
configuration digest to form a permit. It has no access to either credential
directory.

Perform the separately authorized subscription refresh as the dedicated
sender identity using its private registration state. Pause new permits and
drain active dispatch before refresh. Reconcile any pending OAuth refresh
before activation. The activation command performs only local access and
requires the pre-activation configuration SHA-256 from the trusted deployment
record.

```sh
Confluxor.Worker provider-activate-subscription-sender "$SENDER_CONFIGURATION_DIRECTORY" "$SENDER_GRANT_DIRECTORY" "$CURRENT_CONFIGURATION_SHA256"
```

The grant, configuration and existing permit ledger live in separate private
directories. Activation checks the enrolled account binding, the registration
lock, the configured service UID and the original ledger identity. It takes an
exclusive lock on that ledger while publishing the bearer snapshot and
configuration. The sender holds a shared ledger lock during subscription
dispatch. The activation command returns the new configuration digest only
after publication. Enroll that digest before issuing new signatures. Existing
claims remain in the original ledger and prior-configuration permits fail.

If activation stops after creating its pending record, dispatch stays fenced.
Repeat the same command with the original expected digest. The activation
resumes after publication of either file. If the original grant expired, a
fresh verified grant for the same enrolled account can advance the pending
activation. The recorded configuration lineage and original ledger still
apply. If the prior command already finished but its response was lost, reconcile
the recorded configuration digest and the private grant under service
custody before resuming permit issuance. Preserve incomplete refresh and
activation records for reconciliation.

### Local recovery with an expired grant

A personal access token can expire while a dispatch is still uncertain. When
the engineering selection closes both admission and dispatch, the Host checks
the sender with:

```sh
Confluxor.Worker provider-check-recovery-personal-subscription RECEIVER_DIRECTORY ENROLLMENT_PIN [--transport-sha256 SHA256]
```

Unlike `provider-check-personal-subscription`, it accepts the expired grant of
an enrolled route with a personal Build budget. Only authenticated local
recovery can then proceed: journal outcome reads and fencing for
`recovery resolve`, ingress start and timeout shutdown. The Worker registers
the route disabled and available only while its qualification is current, so
routing never proposes it and no permit is issued. A metered workspace, a
route without a personal Build budget, the ordinary check and any open
admission or dispatch still require a current grant. Reconcile a never-sent
attempt this way before rotating the credential and rebinding the sender.

The offline activation command and its interruption recovery are exercised
with synthetic session data. The deployed reference service identity,
credential transfer, native egress and scheduler permit issuance still
require deployment qualification.

## Committed subscription handoff

The dedicated route uses a signed `dedicated-subscription-v1` gateway
qualification at `/v1/dedicated-subscription`. It pins the sender configuration
digest, ES256 authority public-key digest and authenticated HTTPS peer. Route
registration requests a committed scheduler binding. The Worker verifies that
binding and submits the exact upstream body digest and permit intent under
the scheduler handoff fence. The Worker holds only the HTTPS handoff bearer.
The sender's subscription bearer and signing key stay under its service
identity.

The receiver authenticates the handoff bearer against the private
`handoff-token.sha256` receipt and reads the original committed dispatch.
The private `permit-authority.pkcs8` key signs the exact validated intent.
The scheduler rechecks the committed binding, current authority and input
ceilings at provider launch. The sender consumes the original ledger claim
before contacting the provider. If the current scheduler launch expires
during local claim publication, the sender retains that claim but refuses
transport. Valid provider-reported usage remains attributable when the
returned text exceeds the accepted limit. Set `requireCommittedHandoff` in the reviewed
sender configuration to fence the one-shot CLI for this route.

Catalogue-qualified personal imported Build author and review stages,
including revisions, have up to 60 seconds for coordination. The execution
budget, grant coverage and signed sender permit still allow at most 30
seconds for the provider operation. Both windows apply, so time spent in
source and scheduling checks can still reduce available execution time.
Qualification calls and managed routes keep their existing deadlines.

The receiver uses the HTTPS listener and scoped scheduler access below.
The PostgreSQL launch fence acquires a row lock on
`orchestration.scheduler_state` without assigning the sender the Worker
database role. Controlled engineering receipts retain their exact scopes.
Keep production routing fenced until the native service package, actual
custody and end-to-end egress are qualified in
[V12.1](../../milestones/milestone-v12.1-execution.md).
Disclosure, funding, usage reconciliation and live approval remain mandatory.

## Scoped PostgreSQL enrollment

Migration 1042 defines an owner-managed, disabled-by-default sender enrollment
and one scoped authority read. It creates no login or permissions for a
sender. Use a separately authorized, dedicated login with a connection limit
of one or two and no role memberships or elevated role properties. Enroll
only its exact deployment, workspace, provider, signed qualification digest
and generated authority epoch. Deny the login direct table privileges.
The only optional grants are CONNECT to the enrolled database, USAGE on its
orchestration schema and EXECUTE on the exact
orchestration.read_subscription_sender_dispatch function. Do not grant
membership in the Worker runtime, migrator, or owner roles.

The database owner takes SELECT FOR UPDATE on the existing scheduler singleton
before changing enrollment, including disabling a scope or advancing its
epoch. Update the owner-only enrollment table in that same transaction. The
sender takes the same scheduler lock and a share lock on the current enrollment
while it reads the exact dispatch, current member, reserved allowance and
provider limits. Retain the caller transaction during the bounded launch
prefix. Treat no row, malformed evidence or any error as denial. A database
row supplies evidence for the existing C# authorization predicates.

Migration 1043 extends the same grant to current direct, imported and generated
engineering evidence. The read checks the generated parent checkpoint, visible
project membership, current profile, saved intent and immutable source
baseline. For imported work, the reader projects only the bound task and
relevant account mappings; existing Core backlog authority still checks current
assignment and freshness in the caller. Fixture enrollment or an authorized
standalone read does not qualify an operating sender.

Migration 1044 also requires the selected checkpoint's stored ID, job ID,
version and kind to agree with its JSON payload. Corrupt latest rows cause
denial without a fallback to earlier checkpoints. This preserves the normal
Worker read boundary across direct, imported and generated runs.

## Native HTTPS receiver

Run the receiver as the dedicated, non-root service UID. The ordinary Worker
runs under a different UID. The service directory and files are owned by the
sender and use modes 0700 and 0600, respectively. Place the original claim
ledger in a separate private directory outside sender configuration restores.

```sh
Confluxor.Worker provider-check-subscription-receiver "$SENDER_CONFIGURATION_DIRECTORY"
Confluxor.Worker provider-serve-subscription "$SENDER_CONFIGURATION_DIRECTORY"
```

The check validates private custody, pins, key matching and local receiver
configuration without loading the OAuth bearer, opening a database connection
or starting a listener. Only after qualification should the operator start the
listener and supply the separately approved grant. The receiver binds the
explicit IPv4 loopback port and requires TLS 1.3. The pinned certificate must
contain `localhost` in its DNS subject alternative name. The Worker connects
to literal IPv4 loopback for that TLS name without DNS lookup. The receiver
does not register the management API or inherit its listener configuration.
On macOS 15 and later, the optional native frontend uses Apple's
Network.framework server API for the TLS 1.3 listener. The managed receiver
binds only a sender-private Unix socket. The frontend requires the same
effective UID on the connected peer and an owner-only socket directory.
It imports the certificate and key in memory for each process start. The
managed .NET 10 server does not terminate TLS on macOS. [Microsoft .NET 10 transport scope](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/libraries#tls-enhancements) · [Apple identity import](https://developer.apple.com/documentation/security/secpkcs12import)
[.NET certificate name matching](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509certificate2.matcheshostname?view=net-10.0)

Supply the version 1 `native-receiver.json` with the loopback `port`,
`deployment`, `qualificationKeySha256`, `reviewedRuntimeVersion`,
`listenerCertificateSha256`, `minimumVerifiedAt`, `databaseHost`,
`databasePort`, `database`, `databaseUsername`, `databaseRootSha256` and
`authorityEpoch`. Digest fields use uppercase SHA-256. The current signed
`qualification.json` and its pinned public key `qualification.der` are
separate from the listener's `listener.pem`. The direct managed listener
also uses `listener.key`. On macOS provide the exact signed artifact path
and digest as `macTlsIngressPath` and `macTlsIngressSha256`, and a short
physical 0700 `macSocketDirectory` without granting ACLs. It must be
separate from the configuration and permit ledger. Provide the native leaf
and private key in `listener.p12` and its nonempty passphrase in
`listener-password`. Both remain sender-private and pass only over the
child's private standard input. Keep the
sender's permit key, public key and handoff bearer hash in the existing
private files. Store the scoped authority password in `database-password`
and its pinned TLS trust root in `database-ca.pem`. The host uses only the
dedicated sender authority client. It never loads the ordinary management
database credentials.

Build the native frontend on macOS using the distribution builder's
`--with-mac-subscription-ingress` option and an explicit macOS runtime,
such as `--rid osx-arm64`. The runtime archive manifest lists the
executable `Confluxor.SubscriptionIngress` and its SHA-256. Pin that
hash in the receiver configuration. Existing Worker packages
remain independent of this opt-in component. Install only the
reviewed binaries under administrator-owned paths. Do not configure
a TCP listener for the managed macOS backend.

Renew entitlement by atomically replacing the signed qualification with a
newer independently verified observation for the pinned reviewed runtime
version. The receiver reloads it per request, fences previously selected
requests when the signed bytes change, and rejects a rollback behind the
latest observation in that process. Before a restart or restore, reconcile
the minimum verification time with the durable deployment record. A reviewed
configuration or certificate change requires a separately approved
configuration cutover.

On the reference Mac, creating the dedicated service UID, assigning ownership
of protected state, and installing and loading a system LaunchDaemon require
native administrator authority. [Apple system LaunchDaemon installation](https://it-training.apple.com/compliance/tutorials/course/sec050/)

Host egress policy is a separate deployment control. Qualify it for the actual service and verify the ordinary Worker
cannot connect directly to the provider before transferring or refreshing
the account grant. An approved receiver configuration alone does not
authorize inference.

## Dedicated metered receiver

The opt-in `dedicated-metered-v1` gateway uses the reviewed loopback TLS 1.3
receiver at `/v1/dedicated-metered`. Signed route evidence binds the exact
Converse model, endpoint, selected input accounting mechanism, tariff, maximum input and output, approved
price, sender configuration digest, sender permit public key and separate
reconciliation public key. The scheduler commits the exact monetary funding
authority and original reservation. Worker sends only the bounded permit and
receiver bearer. It does not receive AWS credentials through this route.

The `provider-check-metered-receiver` and `provider-serve-metered` commands use
version 2 of `native-receiver.json` with the exact `meteredWorkspace` UUID.
The dedicated PostgreSQL login uses a separate enrollment and only
`orchestration.read_metered_sender_dispatch` through migration 1045. Bind
its workspace, deployment, provider, qualification, funding authority and
epoch. A changed qualification needs a reviewed database enrollment and
receiver restart. The definer checks the effective exact holds under the
scheduler lock. A remote-count route fences CountTokens and Converse before
their respective durable claims. A local route verifies the qualified bound
locally and fences only Converse. [Local accounting and pilot prerequisites](metered-local-token-accounting.md)

The scheduler retains the original exposure hold when the sender cannot prove
the actual upstream request identity and usage. A successful wire observation does not create
an attributable debit by itself. The Worker retains the scoped original
permit hash, provider receipt and observed usage privately. Until an
independent signed debit is verified, it reports the outcome as unknown and
holds the exposure. An eligible bounded response is retained privately.
The normal engineering continuation can use it only after exact signed
settlement and the existing workflow authorization and review checks.
Reconciliation uses the original dispatch and cannot start another invocation.

An authorized independent reconciler can stage the exact signed V1
`finalize-dedicated-metered-debit` envelope in the existing private artifact
directory at `<dispatch-guid-N>.dedicated-metered-debit-inbox`. Stage it using
the deployment's protected write procedure. The Worker verifies the distinct
key and exact dispatch, permit hash, provider receipt, terminal status, usage,
price, currency, and reserved ceiling. Its lookup leaves the staged receipt
untouched. Scheduler recovery and authorized administrator reconciliation use
the same terminal receipt. The engineering workflow still requires current
authority and its own output and review checks. A missing original usage
observation, out-of-bound usage or mismatched debit leaves the liability
held. The actual billing evidence and
single-invocation cohort must qualify independently in V12.1.
[Bedrock billing evidence grains](https://docs.aws.amazon.com/bedrock/latest/userguide/cost-mgmt-request-metadata.html)

### Sender-routed Bedrock control and post-renewal requalification

Under separate Worker and sender UIDs, version 2 of `native-receiver.json` may
include an optional `bedrockControl` object (`stagingDirectory`,
`expectedReconcilerRoleArn`, `reconcilerPublicKeyPath`, optional
`proactiveRenewalWindowSeconds`, optional `reconcilerPublicKeySha256`) and a
distinct sender-private `control-token.sha256` receipt (32 bytes, verified to
differ from `handoff-token.sha256`). When enabled, the metered receiver exposes
four loopback TLS 1.3 (or macOS private Unix socket) routes executed strictly
under `SenderUid`:

- `POST /v1/dedicated-metered/bedrock/readiness`
- `POST /v1/dedicated-metered/bedrock/preflight`
- `POST /v1/dedicated-metered/bedrock/stage`
- `POST /v1/dedicated-metered/bedrock/renew`

`handoff-token` is rejected on `/bedrock/*`, and `control-token` is rejected
on `/v1/dedicated-metered`. The Worker connects via `BedrockSenderControlClient`
using only the endpoint, pinned leaf SHA-256, public root CA, and its own
`0600` control bearer; it never opens `SenderDirectory`, `StagingDirectory`, or
`PermitLedgerDirectory`.

Renewing `bedrock-sender.json` rewrites `configuration.json`, so the existing
v6 `dedicated-metered-v1` qualification pin fails closed until requalified.
Readiness surfaces the drift (`currentConfigurationSha256 !=
qualifiedConfigurationSha256`) while `/v1/dedicated-metered` refuses dispatch.
In sender-routed mode, the Worker forwards its configured `expectedAccountId`
and `expectedSenderRoleArn` on readiness and preflight checks so role drift
reports `NotReady`. Requalify using the two-account flow (qualifier signing key
never resides on the sender or Worker account):

1. Export the non-secret `configuration.json` snapshot, `qualification.der`, and
   prior `qualification.json` to the separate qualifier account. Run
   `Confluxor.Worker provider-requalify-bedrock-gateway` with the qualifier's
   `0600` private signing key and the expected sender role ARN (preserving all
   non-credential bindings). Passing `--sts-expires-at ISO8601` caps
   `StatusExpiresAt` at `min(now + validity, prior.ExpiresAt, tariff.ExpiresAt,
   localAccounting.ExpiresAt, --sts-expires-at)` and fails closed if the
   resulting window is within 30 seconds. Omitting `--sts-expires-at` never
   silently extends validity: `StatusExpiresAt` is capped at the prior
   qualification's `StatusExpiresAt` (failing closed with `SessionExpired` if
   expired or within 30 seconds). Duplicate or malformed `--sts-expires-at`
   flags are rejected.
2. Transfer the newly signed qualification JSON to the sender account and run
   `Confluxor.Worker provider-apply-bedrock-qualification` (optionally with
   `--update-receiver-settings`). For both initial qualification and
   requalification, apply validates active `bedrock-sender.json` (failing closed
   on missing or expired STS expiry), refuses with zero partial writes if
   `StatusExpiresAt` exceeds the active STS credential expiration, and fully
   validates `native-receiver.json` before publishing `qualification.json`.
   `provider-check-metered-receiver` and active `/v1/dedicated-metered` dispatch
   enforce the same STS expiry cap and fail closed when STS expiry is missing.
3. Update database enrollment/selection pins and reload the receiver and Worker.

Readiness evaluation (`/providers/bedrock/readiness`, including sender-routed
control mode) and the portal Bedrock setup view
(`/console/admin/{workspace}/bedrock-setup`) compute and display
`effectiveExpiresAtUtc = min(qualificationExpiresAtUtc, stsExpiresAtUtc)` and
fail closed (never silently extending validity) whenever a required STS or
qualification expiry is missing. When `qualificationExpiresAtUtc >
stsExpiresAtUtc`, readiness returns `NotReady` with a `qualification` finding
(`CustodyTrustSeparationInvalid`, projected as `custody-configuration-invalid`
in persisted provider readiness) while still reporting the capped effective
expiry and blocking dispatch consistently with the metered receiver.

Sender-side CLI staging and activation remain available via
`provider-stage-bedrock-sender` and `provider-activate-bedrock-sender`.

The dedicated personal subscription sender requests identity encoding together
with the event-stream media type. A missing encoding or one explicit identity
coding is valid for an event stream. Other encodings and non-stream responses
are rejected before parsing usage. The sender records a fixed, dispatch-bound
classification for missing media, JSON, other media or unsupported encoding.
A classified response does not establish provider completion or usage.

A pinned personal subscription transport can validate an authenticated success
response with no Content-Type when its bounded identity-encoded body is a
complete Responses event stream. It requires the pinned model, one completed
response, a response identifier and valid usage and output. Explicit malformed
or mismatched media types, unsupported encodings, and truncated or conflicting
completion events are refused. Managed and ordinary Responses routes retain
their declared-media requirements.

### Personal imported Build budgets

The qualified personal ChatGPT sender can select a larger imported Build budget
in the protected sender `configuration.json`. Apply changes through the
installation's pinned sender configuration and catalogue qualification. The
qualification covers the exact sender configuration bytes, and the imported
Build grant and permit reference that qualification. Existing runs require their
original qualification and effective input limits.

For the offline issue #50 fixture, merge these fields into the existing
`route` object.

```json
{
  "outputTokens": 8192,
  "timeoutSeconds": 120,
  "subscriptionInputLimits": {
    "maximumWords": 8192,
    "maximumSerializedBytes": 65536
  },
  "personalBuildBudget": {
    "finalUtf8Bytes": 65536,
    "writableExcerptBytes": 16384,
    "rawStreamBytes": 4194304,
    "coordinationSeconds": 150,
    "catalogueValiditySeconds": 180
  }
}
```

| Setting | Compatibility behavior | Accepted opt-in range |
| --- | --- | --- |
| Input words and serialized request bytes | Existing installed route and input policy | 1–65,536 each |
| Accepted output tokens per dispatch | Installed route, capped at 1,024 | 1–8,192 |
| Final response UTF-8 bytes | 32,768 | 1–65,536 |
| Writable excerpt bytes | 8,192 | 1–16,384, at most the final response limit |
| Raw stream bytes | 262,144 | At least six times the final response limit plus 4,096, at most 4,194,304 |
| Execution and signed permit seconds | 30 | 1–120 |
| Coordination seconds | 60 for imported personal Build | Greater than execution, at most 150 |
| Catalogue validity seconds | 60 | Greater than execution, at most 180 and limited by actual grant expiry |

The protected route sets the installation ceilings. The existing deployment and
workspace input policy can tighten the input limits for the opted-in Build. The
Build policy digest includes the effective input limits and configured proposal
byte limits. The signed permit carries the effective input limits, accepted
output tokens, configuration fingerprint and fixed deadline. The existing run graph's stage context receipt exposes the installation
configuration fingerprint, installation and effective input limits, input
policy origin, accepted output tokens, byte limits and timer settings. The separate
sender `inputTokens` field remains bounded at 4,096 and identifies the route's
qualification contract. The opted-in path checks words and serialized request
bytes before sending.

A new launch needs the complete execution window under current authority. After
handoff, authority withdrawal and actual expiry still apply, and the original
permit deadline bounds the send. The standalone sender has a 35-second process
cutoff and the opted-in route requires the committed receiver handoff. The
receiver shutdown allowance follows the installed execution budget.

The macOS TLS ingress keeps the existing 40-second connection limit for the
compatibility route. A longer qualified provider window gets up to ten
additional seconds for setup and response handoff, within a 910-second hard
limit (a 900-second provider window plus ten seconds). Before this change the
hard limit was 310 seconds, so a route above 300 seconds needs a rebuilt ingress
selected as an ingress-only upgrade (below). This connection allowance preserves
the signed provider deadline.
The receiver still requires the exact pinned ingress executable.

For an explicitly approved ingress-only upgrade, keep the enrolled settings
as `native-receiver.ingress-predecessor.json` and pin those exact bytes through
`subscriptionIngressPredecessorSha256` in the engineering selection. The
original enrollment marker and journal continue to bind that predecessor.
The Worker accepts the current settings only when their changes are confined
to the ingress executable path and digest and the selected binary verifies.
Refresh catalogue visibility and rebind the disabled sender to the resulting
qualification before using the upgraded receiver.

An approved listener certificate renewal uses the same predecessor, with or
without an ingress upgrade. While the installation is stopped and closed, keep
the enrolled certificate as an owner-only `listener.enrolled.pem`. Issue the new
certificate with the same key and the same name, and replace `listener.pem` and
`listener.p12`. Then set `listenerCertificateSha256` in `native-receiver.json`
and pin the new settings in the engineering selection. The Worker requires the
retained certificate to match the enrolled digest, the new one to match the
selected digest, an identical subject, issuer and public key, and a later end.
A listener with a new key needs a new enrollment. The handoff credential names the
certificate it was issued for. After a verified renewal the Worker keeps using that
credential, and TLS accepts only the renewed certificate. Do not edit the credential
inventory. Refresh catalogue visibility
and rebind the disabled sender afterwards, as for an ingress upgrade.

The subscription request leaves upstream generation under provider control.
Confluxor locally enforces response-byte and accepted output-token limits. A
four-dispatch run at 8,192 tokens needs 32,768 tokens in each applicable account
before existing usage, holds and other commitments. The qualification uses its
own exact route budget and reservation. A qualification selection for an
opted-in sender sets `scope.useInstalledBuildBudget` to true and pins the same
route and configured output token count. Legacy qualification selections
retain their 1,024-token ceiling.

The input-policy APIs apply to existing input limits. The remaining opt-in
settings currently use the protected installation file. Portal, CLI and API editing for those settings remains an interface gap. The
existing run-graph API exposes the receipt. Dedicated portal and CLI budget
editors are outside this candidate.

#### Administrator ceilings

The existing route fields select operational defaults for that provider. The
optional `route.personalBuildBudget.ceilings` object authorizes the upper
bounds for those settings. The entire sender configuration is pinned to the
catalogue qualification. Raising a ceiling alone leaves the selected defaults
unchanged. Apply the new pinned configuration and qualify its new identity to
use a different budget. Existing sealed runs require their recorded identity.
Route files without `ceilings` retain the earlier pilot validation profile.

This example authorizes values above the pilot defaults. It does not select them.

```json
{
  "input": {"maximumWords": 15000, "maximumSerializedBytes": 192000},
  "outputTokens": 16000,
  "executionSeconds": 190,
  "coordinationSeconds": 240,
  "catalogueValiditySeconds": 290,
  "finalUtf8Bytes": 120000,
  "writableExcerptBytes": 32000,
  "rawStreamBytes": 8388608
}
```

Workspace input policy intersects the provider defaults. A pinned Build
configuration selected for a project workflow can also set
`personalBudget.input`, `personalBudget.finalUtf8Bytes`, and
`personalBudget.writableExcerptBytes` to restrict the source and proposal
limits. The execution, catalogue, stream and output-token settings currently
apply to the qualified provider route. The existing stage receipt reports the
effective values for inspection through the run graph. The installation ceiling
type is a serializable contract for future management clients. Existing
deployment and workspace input-policy write interfaces retain their earlier
65,536 representation. Larger installation input budgets can be selected and
used without a stored input override.

#### Fixed implementation bounds

- The managed transport limits a request body: 256 KiB by default, and up to 768 KiB
  (786,432 bytes) for a personal Build route that selects it. The pinned TLS bridge
  has no limit of its own. The personal subscription transfer is bounded by the route's `timeoutSeconds`, at most 900
  seconds, through the bridge's `ox_curl_transfer_revocation_v2`; earlier
  exports keep a fixed 300-second deadline. A route above 300 seconds needs a
  bridge with that export and fails closed at sender startup without it, and
  `hybrid-required` routes stay at or below 300 seconds. The operator-selected
  route timeout, the installed `personalBuildBudget` ceilings and each Build
  stage's `startToCloseSeconds` set the effective bound; 900 seconds is only the
  technical maximum. Every dispatch still needs that much remaining grant and
  credential validity, and the credential refresh lead grows with the largest
  provider stage (`max(120, stage + 10)` seconds). Serialized personal subscription input remains within
  that request limit. A bounded metadata allowance and exact base64 framing
  determine the separate signed permit and envelope bounds.
- The database sender authorization (`orchestration.read_subscription_sender_dispatch`)
  accepts a sealed `ExecutionSeconds` of at most 900 seconds from migration 1057.
  Migration 1056 refused anything above 300 seconds (`reason=execution-window`),
  so a route above 300 seconds also needs 1057 applied. The request deadline must
  still fall within the sealed window and the job lease.
- The staged output store and reader share a 256 KiB per-response allocation
  boundary. Excerpts fit the response boundary. The larger Build tree and
  source-capture bounds remain independent.
- The SSE reader buffers and parses complete events with an absolute 16 MiB
  allocation limit. The administrator may choose a smaller wire budget.
  Receipt framing reserves six encoded bytes per final UTF-8 byte plus fixed
  metadata space.
- Coordination includes a settlement margin within the scheduler's one-hour
  lease bound. Catalogue lifetime stays within the scheduler horizon and the
  current grant expiry. Each request keeps its original signed deadline.
- The native result counters are integers. Whole-run output-token provisioning
  must sum four bookings without overflow. Account capacity and independently
  qualified provider capabilities also constrain execution.
- Separate bounds for credentials, certificates, metered contracts and generic
  attestations continue to apply. The legacy sender deadline remains the
  compatibility fallback for dispatches without a sealed personal Build budget.

The next additive migration reads the personal Build execution limit from the
durable dispatch receipt. The database continues to require the same restricted
sender identity, current membership, source, reservation and lease. It retains
the older deadline behavior for bookings without this receipt. Apply the
migration only through the normal installation procedure after independent
qualification.

#### Upgrading a quarantined installation

An installation can explicitly select a version 2 personal output admission
file through the existing owner-pinned output-policy settings. Pin the exact
owner, workspace, provider, global and provider output account IDs, original
limit, authorized output limit, maximum response tokens and quarantine receipt
bindings. The quarantine list includes all earlier pinned entries and can name
additional exact unresolved qualification operations. Each entry must still
match its original dispatch and held reservations. A missing or changed binding
closes the override. Version 1 retains its earlier admission behavior.

Configure the personal Build budget before using the owner-authorized sender
activation to raise its selected output tokens. The requested route value must
match the output-policy response-token limit and fit the installed route ceiling.
Requalify the changed sender configuration before sending. The configured output
limit is total capacity, inclusive of existing holds and consumed usage. For
example, four 8,192-token bookings and 7,168 held tokens require at least 39,936
tokens in both applicable accounts before other obligations. Startup validates the pinned original account definitions against the authorized
override without reprovisioning them. The scheduler separately checks the exact
quarantined reservations when admitting work. A qualification probe
reserves the full selected route limit because the subscription request has no
provider-enforced output cap.

#### Catalogue renewal and response persistence

Before an imported personal Build starts its next stage, it checks whether the
existing catalogue observation covers a full execution window. If the
observation is still valid and falls short, it makes a bounded visibility
request through the pinned catalogue transport. Renewal requires the same
installed identity, sender configuration, activated credential and grant.
Withdrawal, an expired observation or an unavailable route denies renewal.
Renewal does not refresh OAuth credentials. Each native send keeps the deadline
in its original signed permit.

The generated policy measures the final response and all recovered stage
responses in strict UTF-8. The artifact store independently applies its
technical byte limit and strict decoding. The direct Build route uses the
compatibility response-byte profile. Larger configured Build budgets apply to
the imported stage graph.

### Request encoding and the carried-author review renewal

Stage requests and the single-message subscription envelope are serialized with
compact JSON (`CompactJson`). Every limit check measures the exact bytes that are
transmitted. The permit handed to this sender escapes its prompt the same way, so
it stays within the route's request limit plus 8,192 bytes (`PermitBytes`) that
the Worker, the sender authority and the sender each enforce. For a personal Build
route the hybrid TLS bridge accepts that permit size too. Requests made only of ASCII text without HTML-sensitive characters
are byte-identical to earlier releases. A stage request over the effective byte
or word limit blocks the run with `InputLimitExceeded` before any send.

`POST …/renew-admitted-review` accepts an optional request body of operator
review evidence: `Content-Type: text/plain` (UTF-8 or no charset), a
`Content-Length` of 1 to 4,096 bytes and no transfer encoding. The body must be
strict UTF-8 with no NUL, not blank and free of credential patterns. Any other
body is refused with 400 and nothing is committed. A deployment that cannot cap
the request body refuses with 503.

### Recovering a stage that was sent but never resolved

A stage request that the sender received but whose outcome never arrived (for
example, cancelled in flight or a dropped connection) stays
`ReconciliationRequired` with reason `UncertainDispatch`. Its reservation stays
counted at the full assumed output ceiling, and its sender claim refuses a
second send. If the sealed Build policy allows one attempt per stage, neither
the scheduler nor an ordinary recovery may retry it. This differs from a request
the sender attested as never sent: that attempt does not count against the cap.

Recovery takes two explicit owner operations (`workspace:admin`, by the run's
own principal):

1. `POST …/runs/{run}/renew-admitted-stage?operation={uuid}&dispatch={uuid}`
   names the unresolved dispatch, which must be the latest attempt of the run's
   current stage. It needs a valid `executionRenewal` window later than the
   admitted grant, like the review renewal. Every earlier stage must have exactly
   one accepted attempt (completed, confirmed, exactly received, terminally
   settled, holding nothing, with its staged output). The renewal carries those
   attempts to a new `AuthorityRenewed` checkpoint and never dispatches them
   again. It records the named dispatch and reopens the run and stage windows. It
   settles, releases and attests nothing. Replaying the same operation is
   idempotent. It returns 200 `{"state":"StageReady"}` or 409.
2. `POST …/continue/recovery` with `uncertain=true` registers exactly one
   successor (attempt n+1) for that dispatch under the renewed checkpoint. The
   successor must use the predecessor's exact request digest. It is exempt from
   the attempt cap only for that one predecessor, which the renewal fenced. A
   second successor, a retry of the successor, different inputs, a predecessor
   that the current checkpoint does not name, or an attested-unsent predecessor
   is refused.

Late results are fenced. Only a stage output confirmed against the current
checkpoint is accepted, and stage outputs are insert-only, keyed by run, stage
and ordinal. The predecessor can therefore never supply the stage output. A late
outcome only settles its own accounting:
- Before the renewal, it resolves the stage as usual and the renewal is refused.
- After the renewal and before registration, the recovery still binds the
  predecessor's exact version. Repeat it with the new version.
- After registration, it neither withdraws nor blocks the successor.
- A later stage renewal treats a fenced attempt like an attested non-send. It is
  superseded and never carried.

A credential refresh can rebind the
sender while such a run waits, Queued and uncancelled, at its interrupted stage.
The rebind guard accepts only that shape (see
`tests/independent/pilot/test_uncertain_stage_run_rebind.py`).

### Continuing a run whose grant lapsed between stages

A run with several revision rounds can outlast one admitted grant. If the grant
lapses before the next stage is registered, no request exists for that stage and
there is nothing to recover. After the grant expires, refresh the credential,
rebind the sender, sync the personal catalogue and set a later
`executionRenewal` window. Then call
`POST …/runs/{run}/renew-admitted-stage?operation={uuid}` without `dispatch`.

The renewal carries every accepted earlier stage and reopens the run and stage
windows, and the run continues normally. It is refused with 409 if any attempt
of the current stage may have been sent. Name the dispatch instead when that
attempt was sent and is unresolved.

The same call also serves a stage whose attempts the sender attested as never sent.
It then only reopens the stage. Register the one successor with
`POST …/continue/recovery` without `uncertain`, naming the latest unsent attempt.
That attempt keeps its zero settlement and does not count against the attempt cap.

The rebind guard accepts such a run only while it is open or blocked on a deadline at
a revision stage. Every attempt must belong to an earlier stage or be attested as
never sent, with no usage, held capacity or output. It also accepts
a failed run that retains an unresolved request. See
`tests/independent/pilot/test_waiting_revision_run_rebind.py`.

### Revising stored subscription input limits

The installation provider-configuration input-limits operation uses the current
deployment revision and a unique operation ID. The workspace provider-input-limits
operation uses the current workspace and installation revisions. A larger
personal Build limit requires an eligible, qualified installed route with an
explicit input ceiling. A deployment change can select a value within that
route's active input limits. A workspace change can narrow the deployment
setting. An explicit empty workspace override list removes workspace overrides.

Migration 49/1049 sets the stored range to 256 KiB. A route may have a larger limit
of its own, up to 768 KiB, but a stored installation override cannot state one. It
preserves existing deployment events and workspace overrides. After upgrading a
route, use the authorized operations to revise old explicit restrictions. A
legacy route still applies its legacy input bound. Both PostgreSQL launch paths
check the sealed workflow budget and prompt digest against current authority. Migration 50/1050 aligns
the restricted reader with the stored checkpoint flag for personal dispatches.
It verifies the same exact legacy binding fields.


### Upgrading an installation with unresolved author operations

A version 2 output-admission policy can list expired author operations in its
existing quarantine array alongside qualification operations. Each author entry
uses its original qualification and is validated against its historical imported
Build checkpoint, dispatch, lease and full held reservations. Current legacy
qualification pins must still agree with the version 2 list. Any missing evidence
or unexpired entry denies the mixed selection. Admission isolates expired local
concurrency for an eligible new claim. Original output and financial holds stay
booked, even if they consume the rest of the new ceiling.

Use `subscriptionInputLimits` in installed native sender JSON. The installation
ceiling authorizes the selected route limits. Existing deployment and workspace
input overrides remain active until their authorized revision. Calculate each
applicable output account from the planned stages, existing reservations and
usage, and the full output reservation for any concurrent qualification.

For a stopped named profile with mixed history, pin the version 2
`personal-output.json` in the closed selection before running
`rebind-disabled-subscription-sender`. Include every retained qualification
and unresolved author operation. Keep the individually pinned qualification
plans in the selection. The Host checks each author against its actual parent
checkpoint, the accepted remote Git intent and its sealed source, and verifies
the dispatch evidence and reservation digest. Author recovery permits use the
canonical lowercase hexadecimal digest emitted by the accepted recovery
contract. Multiple authors can refer to the
same parent. Extra provider jobs with unsettled effects or an unlisted child of
a preserved parent cause refusal. The rebind leaves the sender disabled and
changes only its qualification. The existing
`--accepted-author-sha256` path still requires its separate proof and consumed
permit. Retain the exact cold backup for rollback.

A source-sealed legacy Build successor with a recorded author adoption may
remain queued during this disabled-sender rebind. Host accepts that parent
only when its original uncertain review is in the verified mixed-history
manifest and the successor has no review child, reservations, settlement or
draft intent. Review dispatch still requires fresh authority and capacity.

A Build run that has finished is also inert for this rebind. Its job must be
Rejected or Cancelled and its lifecycle Failed or Cancelled. It must never have
been claimed, and it must hold no reservation, settlement or draft intent of its
own. Every stage attempt must be Completed, governed, confirmed and terminally
settled for the same provider with nothing held. Any other stage refuses the
rebind.

A Build run that the scheduler blocked before its first stage existed is inert
once `run cancel` has cancelled its undispatched job. The cancellation also
confirms the job terminal. Its lifecycle must be Blocked by
ExecutionDeadlineExceeded or RunDeadlineExceeded, and no stage job may exist
for it. The other conditions above still apply: governed, never claimed, and no
reservation, settlement or draft intent. A blocked run whose job is still
Queued refuses the rebind; cancel it first. A confirmed job on any other
lifecycle still refuses.

A Build run interrupted at or before a provider stage is inert once `run cancel`
has cancelled and confirmed its never-claimed job. Its lifecycle must be
Admitted through Revising, or Blocked for a recoverable reason with one of those
as its resume target. It must have at least one stage attempt. Each attempt
must be either Completed, confirmed and terminally settled with nothing held,
or an unresolved personal subscription request. Such a request is:
- ReconciliationRequired (UncertainDispatch), claimed once, with its lease
  expired;
- bound by its exact Dispatched event and recomputed reservation digest;
- counted at the assumed output ceiling on both the global and provider
  accounts, with nothing held, no settlement and no reported usage.

Cancellation does not settle or attest that request. It stays uncertain at its
full ceiling, and the sender's existing claim refuses a second send. A run
whose job is still Queued, any other live or holding stage, and any unrelated
live or unsettled operation still refuse. Cancel before editing the issue:
`run cancel` needs the issue content the run was sealed with and a fresh
source sync.

### Read-only subscription capacity and budgets

Use `platform finance personal-capacity` in the CLI or
`GET /api/v1/platform/finance/personal-capacity` from the management API.
The personal installation owner needs the existing installation finance read
grant and corresponding session scope. The response reports declared capacity,
consumption and reserved amounts for global and provider OutputTokens and
ConcurrentExecutions accounts. A reserved concurrency slot can belong to an
expired uncertain dispatch. When configured, the response shows the pinned output overlay separately.
The response does not subtract quarantine occupancy or treat the overlay as
available capacity. Use workspace recovery to read
uncertain dispatches, their lease expiries and their retained output and
concurrency reservations.

The deployment input-limit read includes the stored override and qualified
route budget when available. The workspace provider read reports workspace
input overrides. Read the stage context's subscription budget from the run
graph for the effective limits and origin recorded at dispatch. The graph still
requires the run's existing workspace and source authority.
