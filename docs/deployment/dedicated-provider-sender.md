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
