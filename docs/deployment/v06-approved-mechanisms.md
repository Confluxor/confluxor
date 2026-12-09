# Optional V06 transport and recovery mechanisms

The stock configuration retains its existing direct management listener,
configurable classical HTTP, verified PostgreSQL TLS and subscription-first
reference preferences. Select each optional transport in trusted deployment
configuration. Provider, authentication, funding, hosting, execution, OS,
hardware and topology remain independent. [Current qualification](../verification/v06-final-candidate.md)

## HTTPS and the management hop

The deployed native library must be installed by the operator in a canonical,
independently controlled, immutable location, together with its verified
dependency closure. Set `ORCHESTRIX_HYBRID_CURL_LIBRARY` to its exact absolute
path and `ORCHESTRIX_HYBRID_CURL_SHA256` to its approved file digest. Select
`hybrid-required` in a signed qualified gateway envelope. The handler permits one fresh HTTP/1.1
TLS 1.3 transfer on `X25519MLKEM768`, verifies the peer before application
bytes, and has independent redirect, proxy, resumption and reuse restrictions.
A signed gateway's leaf pin applies to its issuer connection. The direct signed
provider connection has independently verified endpoint hostname and trust.
Native settings remain outside Core. [ADR 0046](../adr/0046-connection-owned-hybrid-transport.md)

Managed Jira and GitHub sync uses `ORCHESTRIX_WORK_SOURCE_HTTPS_POLICY=compatible`
by default. The scheduler holds current source authority across each nonblocking request write. A
WorkSources deployment selecting `hybrid-required` requires a pinned bridge
with the version-1 source connection, send, receive and close exports.
GitHub and Jira keep stock HTTP/1.1 framing. The bridge establishes only a
verified HTTPS connection before the scheduler and credential epoch authorize
its actual writes. Gateway-only artifacts still refuse strict source sync.
The strict gateway path uses its existing transfer export.
[Source invocation](../verification/v06-work-source-invocation.md)

The qualification build linked exact libcurl 8.23.0 and OpenSSL 4.1.1. The
deployment input record covers source, licence and local runtime dependencies.
Distributions need independently verified artifact hashes, provenance,
vulnerability decisions, appropriate runtime roots, platform-specific linkage and
installed testing. [Native distribution inputs](../../deploy/crypto/README.md)

The optional Envoy template targets the versioned 1.39.6 contract. Specify
`ORCHESTRIX_MANAGEMENT_INGRESS_PORT`, `ORCHESTRIX_MANAGEMENT_INGRESS_ROOT_PEM`
and `ORCHESTRIX_MANAGEMENT_INGRESS_CLIENT_SHA256` on the Worker. The private
loopback mTLS hop pins Envoy's dedicated client leaf and its configured issuing
root. The Worker uses a separate port from its direct listener and requires the
original configured application Host. `ORCHESTRIX_MANAGEMENT_DIRECT_LISTENER=disabled`
selects ingress-only access. Envoy sets the request evidence on the forwarded
request and the Worker compares the exact method and raw target, enforces the
20-second lifetime, and journals each nonce before routing. Clients still
authenticate to Orchestrix normally. The nonce file belongs to the private
Worker state directory. A saturated journal refuses admission until its active
nonce window drains. Use one Worker per ingress target. Before multiplexing
across distinct Workers, qualify shared replay authority. The ingress evidence
covers the downstream TLS connection and the authenticated forwarding hop;
consumer authorization remains separate. [Envoy template](../../deploy/management/envoy-hybrid.yaml)

For a managed ingress trust rollover, include the `ingress-trust` backend in the operator credential epoch. Its artifact is SHA-256 of the ASCII lines `orchestrix-ingress-trust-v1`, lowercase SHA-256 of the DER issuing certificate and lowercase SHA-256 of the DER forwarding client certificate, each terminated by LF. The chain engine and peer pin use those same loaded inputs. Each handshake and forwarded request checks the process epoch. A fenced process cannot resume under a later epoch. Activate or roll back through the credential coordinator with independent receipts for former-hop drain, old-root and peer denial, new-peer acceptance and request-bound evidence. Installed Envoy and cross-platform negotiation still require native qualification.

Stage each trust version in the Worker versions mount and keep its matching
Envoy certificate and private key in separately controlled custody. Render the
Envoy template against the approved forwarder material. Publish the exact
`fence` through `deploy/recovery/credential-epoch.py`, drain both former
processes, and obtain the independently pinned backend proof. Use `activate`
for the proposed trust, or `rollback` while fenced to restore the independently
approved prior trust. Restart both processes with the exact selected version.
If terminal publication was interrupted, replay its exact command before
another transition. [Rollover verification](../verification/v06-ingress-trust-rollover.md)

The current Npgsql 10.0.4 option callback receives .NET's
`SslClientAuthenticationOptions`. The supported surface has protocol and
cipher policy but lacks a named-group restriction or negotiated-group accessor
before PostgreSQL startup/authentication. A server singleton group policy on
PostgreSQL 17 or 18 can independently restrict the server. It does not provide
the client's same-connection proof. The product continues to reject the strict
Npgsql profile while preserving VerifyFull and SCRAM on the classical profile.
This is the supported-profile interpretation of R-SEC-036's existing
“where available” requirement. [Npgsql API](https://www.npgsql.org/doc/api/Npgsql.NpgsqlSlimDataSourceBuilder.html)
· [PostgreSQL server group policy](https://www.postgresql.org/docs/18/runtime-config-connection.html#GUC-SSL-GROUPS)

For the Windows isolated guest, set the catalog's transport policy to
`hybrid-required` and specify an existing private NTFS `evidenceDirectory`.
The pinned client restricts KEX and each rekey to
`mlkem768x25519-sha256` with the existing exact host pin. Evidence is captured
from the same invocation's private OpenSSH log. Guest launch remains fenced by
the existing checkpoint and ownership mechanism. Native Windows x64 and ARM64
binaries and installed rekey behavior are qualification gates.
[Guest execution settings](../../deploy/engineering/README.md)

Git's local snapshot helper performs no network transfer. Stock publication
can select `https-classical` with an exact repository, a dedicated credential,
verified chain and hostname, and a repository-specific peer SPKI pin.
`ssh-hybrid` selects the separately qualified POSIX OpenSSH transport. Its
exact client and host-check executable, repository, credential and host key
bind the Git invocation. The client restricts initial key exchange and rekeys
to `mlkem768x25519-sha256`. The host check requires evidence of the initial
group before user authentication, and the transfer's retained evidence is
checked on completion. Native target qualification is tracked separately.

Git-owned strict HTTPS remains unavailable. Its HTTPS helper has no maintained
pre-authentication group restriction or same-connection group proof. A typed
GitHub API request using libcurl qualifies its own transfer. The supervised
guest SSH session supplies separate evidence for its execution path.
[Connection ownership and evidence](../adr/0046-connection-owned-hybrid-transport.md)

## Archive sets and credential transitions

Use `deploy/recovery/archive-set.py` in an operator-owned POSIX custody
directory. Service writers must publish through the selected set's writer
entry point. The inventory records exact ciphertext and plaintext seals,
reader identities, retention and the current writer. `begin` fences old writes
and selects the proposed replacement. Stage each archive with the old reader
and new public certificate. Confirm each replacement with the separate new
reader and its independently retained ciphertext pin. Activate against the
exact complete confirmation-map digest. Historical decryption requires its
separate exact approval after normal reader withdrawal. Retirement remains
blocked while archived data needs the historical key. Physical custody of
recovery keys remains with the separately authorised operator.

Each archive action takes an exact JSON approval and SHA-256 supplied
independently to the command. Use `--help` for arguments and the additive
two-archive fixture for worked synthetic approvals. The existing POSIX and
Windows single-archive procedures continue to use their own interfaces.
Windows archive-set coordination remains open.
[Archive-set fixture](../../tests/independent/recovery/archive-set/check.py)
· [Existing custody procedures](recovery.md)

The optional credential epoch binds one Worker lifetime to an exact active
operator epoch pin. Set
`ORCHESTRIX_MANAGEMENT_CREDENTIAL_EPOCH_FILE` and
`ORCHESTRIX_MANAGEMENT_CREDENTIAL_EPOCH_SHA256` under independently
controlled deployment configuration. `deploy/recovery/credential-epoch.py`
publishes an atomic fence before activation or rollback. A process observing
the fence stops admission, refuses TLS and new pool checkouts and drains.
Npgsql clears the local pool when a fenced checkout is attempted. Backend
authorities still perform and prove server-side credential revocation and
physical-session retirement. The typed cutover proof must show the relevant
old-credential refusal, current trust or identity and verified replacement.
The hosted diagnostic queue requires a canonical POSIX coordinator marker
named `credential-epoch.json` and its private stable `rotation.lock` for
durable queue writes when a credential epoch is configured. This applies
to marker-only and managed-listener profiles. Admission and completion hold a
shared lease through snapshot replacement. When the coordinator holds the
exclusive lease, the Worker refuses new admissions or leaves queued work
pending without changing the snapshot. Uncoordinated epoch profiles cannot
write queue state. Queue deployments without a credential epoch continue to
use their local queue ownership.

On rollback, use an independently confirmed new epoch with verified restored
material. The credential command deliberately depends on independently
witnessed backend proofs. The optional [PostgreSQL runtime-login command](postgres-login-cutover.md) performs server-side withdrawal, physical-session retirement, observation of a separately staged replacement and admission while the Worker stays fenced. Independent login checks, installed interruption qualification and other backend lifecycle operations remain open. [ADR 0047](../adr/0047-archive-and-credential-epochs.md)

### NTFS archive set and selected credential artifacts

The Windows Worker exposes `archive-windows set-init`, `set-write`,
`set-confirm-write`, `set-begin`, `set-stage`, `set-confirm`, `set-activate`,
`set-withdraw`, `set-recover`, `set-retire` and `set-status`. All require a
private NTFS `--root`, a version 1 JSON `--approval` with
`--approved-sha256`, plus the trusted `--openssl` and `--openssl-sha256`
arguments. Use the native fixture for action fields, certificate and key
arguments, and the activation digest. Each recovery approval binds its
exact destination. Capture the returned confirmation-map seal and
independently review the complete inventory before writer activation.
If ciphertext survived interruption without an inventory acknowledgement,
confirm it with the corresponding reader and the approved exact digest.
Archive key custody and actual destruction after eligible retirement remain
operator responsibilities. [Native fixture](../../tests/independent/platform/windows-archive-set/SetLifecycle.ps1)

The active epoch's `management-tls` pin is SHA-256 of the selected DER leaf.
The `oidc` pin covers the configured identity JSON bytes and
`postgres-trust` covers the exact VerifyFull PEM bundle. The Worker uses
the verified bytes for backend composition. Preserve separate OIDC withdrawal
evidence, exact listener identity, and independent PostgreSQL server-side
authentication and session removal. Early v1 fence-only markers can still
withdraw an old process. [Credential and trust rules](../adr/0047-archive-and-credential-epochs.md)

### Qualified gateway credential versions

On POSIX the Worker selects a provider custody inventory with the existing credential epoch's public `provider` digest. Configure `ORCHESTRIX_MANAGEMENT_PROVIDER_CREDENTIAL_VERSIONS` with the canonical absolute public inventory path, and `ORCHESTRIX_MANAGEMENT_PROVIDER_CREDENTIAL_DIRECTORY` with a separate, private 0700 directory. The active epoch uses the existing `credential-epoch.json` and `rotation.lock` in its private coordinator directory. The versions inventory contains only public binding data.

```json
{"version":1,"routes":[{"provider":"example","model":"example-model","binding":"ORCHESTRIX_GATEWAY_TOKEN_<64 uppercase hex>","credentialVersion":"33c22246-778f-476a-8264-ee96cf7e2b95","commitment":"<64 lowercase hex>"}]}
```

Use the signed gateway route's existing credential binding. The custodian supplies the adapter's JSON credential envelope on private redirected standard input to `dotnet Orchestrix.Worker.dll provider-credential-version stage PRIVATE_DIRECTORY VERSION_UUID`. Staging creates a new service-owned, mode-0600 file exclusively. Only the public HMAC-SHA256 commitment is returned. Record this in the approved inventory. Its fresh, private, random 256-bit key stays in the staged version. The Worker verifies the commitment over the exact credential before use. Replacing either the file or its contents under the same UUID is refused. Use `provider-credential-version inspect PRIVATE_DIRECTORY VERSION_UUID` to recover the commitment after an ambiguous staging result. Assign fresh UUIDs to replacements and retain earlier versions according to custody policy. Every signed route must have one exact matching provider, model and binding. A selected provider epoch refuses unsupported catalog or storage combinations. An invocation with missing, withdrawn or unusable custody does not fall back to an environment token.

The Worker holds the coordinator's shared rotation lease through the bounded gateway invocation and any native-instrument settlement. The coordinator can acknowledge a fence after those local readers release it. Before an ordinary activation or rollback, independently confirm old runtime drain, old credential refusal at the external service and new scoped access. Server-side credential administration and Windows custody require separate mechanisms and qualification.

### Retire one POSIX provider version

Include `providerRetirement` in the independently pinned next `fence` approval.
Its version-1 fields are `custody`, `previousInventory`,
`replacementInventory` and `credentialVersion`. Use the same canonical private
custody directory as the Worker and supply private copies of the two exact
inventories and the old credential UUID. The fence changes the provider
artifact alone. The replacement keeps all route bindings and replaces the
selected UUID and commitment. The coordinator fences the Worker before writing
the durable local retirement marker in custody. Replay the exact fence if the
marker write is interrupted. The Worker refuses retired UUIDs in the active
epoch floor and in private custody. Retained private envelope bytes and
historical archive readers continue to follow their separate custody policies.

The independently approved terminal proof contains the provider entry with
`oldActivationFenced`, `oldRuntimeDrained`, `oldUpstreamCredentialDenied`
and `newScopedCredentialVerified`. The upstream fact must come from the
selected external credential authority. Local retirement does not supply it.
The dedicated withdrawal resumes forward to the exact replacement. A return
to the retired version is refused. External service administration and any
potentially billable verification still require their own operator authority.
[Disposable verification](../verification/v06-provider-credential-withdrawal.md)

### Selecting retained backend versions across restart and rollback

The installation may keep multiple independently staged public identity profiles and PostgreSQL root bundles. Set `ORCHESTRIX_MANAGEMENT_IDENTITY_VERSIONS` or `ORCHESTRIX_MANAGEMENT_DB_CA_VERSIONS` to the corresponding canonical directory. For each backend the active epoch selects `<directory>/<lowercase artifact SHA-256>/identity.json` or `roots.pem`. Each digest identifies the exact file bytes. Use either the versions directory or its existing single-file option. An effect-time OIDC recheck on an already authenticated connection also verifies that its process epoch still holds. A rollback requires a separately approved new active epoch. A previously fenced Worker continues to refuse access.

On POSIX, `ORCHESTRIX_MANAGEMENT_TLS_VERSIONS` selects a retained directory named by the SHA-256 of the DER leaf. Stage its certificate as `listener.pem` and its matching private key as `listener.key` under the existing private key mount ownership and permissions. The public leaf is checked before loading the key. On Windows, `ORCHESTRIX_MANAGEMENT_WINDOWS_CERT_SHA256=credential-epoch` selects the exact active leaf from the existing purpose-specific LocalMachine certificate store. Preserve the controlled prior versions for authorised recovery. Continue to provide the independently approved process epoch digest. Verify the old listener stopped, former sessions drained, prior trust refused, and new hostname and peer accepted before declaring a cutover qualified. Changes to installed PKI and identity-provider accounts require their separate operator authority.

The ingress forwarder can likewise retain versions under `ORCHESTRIX_MANAGEMENT_INGRESS_VERSIONS`. Each digest directory contains its approved `trust.txt` and the matching `root.pem`. The descriptor consists of three LF-terminated ASCII lines containing `orchestrix-ingress-trust-v1`, the lowercase SHA-256 of the root DER and the lowercase SHA-256 of the forwarder's client leaf DER. Configure either this mount or the explicit root and client-pin pair. The live mTLS callback uses the validated root and exact peer. The installed Envoy listener still requires its own drain, restart and client-connection evidence.


For a direct POSIX listener changing trust roots, an optional managed listener
can bind the Worker lifetime to the epoch and require a confirmed physical
loopback probe before publication. [Managed listener cutover](management-tls-cutover.md)

The optional managed OIDC profile couples exact identity bytes with an observed
stock token-verification receipt and a retained revocation floor.
[OIDC cutover and custody](management-oidc-cutover.md)
