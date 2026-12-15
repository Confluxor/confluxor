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

For subscription use, the qualified full-input framing contract must cover
the exact serialized request for the approved model revision. The public
preview account-linkage contract alone does not supply this proof. For
Bedrock, the exact private counter and sender credentials must be matched to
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
