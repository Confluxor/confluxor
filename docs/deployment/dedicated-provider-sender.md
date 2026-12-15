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

Deployment must provide the independently qualified HTTPS listener and an
explicitly scoped scheduler access path for the receiving service. The
implementation exposes a receiving handler and reuses the scheduler's
authority interfaces. The PostgreSQL launch fence acquires a row lock on
`orchestration.scheduler_state`. A read-only database role cannot serve it.
Qualify a separately scoped role for that authority operation or use an
isolated authority broker, then qualify the native service package and
end-to-end egress. Keep this route fenced until those gates pass. The existing disclosure,
funding, usage reconciliation and live approval requirements also apply.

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

Build the native frontend as an opt-in part of the Worker publish on
macOS using `-p:ConfluxorPublishMacSubscriptionIngress=true` with the
explicit target runtime, such as `-r osx-arm64`. Include the resulting
`Confluxor.SubscriptionIngress` in the approved payload manifest and pin
its exact hash in the receiver configuration. Existing Worker packages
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
