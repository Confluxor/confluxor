# Draft cryptographic bill of materials

This is a source-level inventory. Runtime backends, selected algorithms,
certificates and deployed network paths still require evidence by target.

| Boundary | Mechanism and ownership | Exposure and held evidence |
| --- | --- | --- |
| Optional G management | Kestrel with the OS TLS backend. IPv4 loopback HTTPS, configured minimum 1.2 or 1.3 and operator PEM certificate/key. Fixed-time comparison of distinct 32-byte bearer tokens. | Validate trusted name and chain, private key handling, enabled versions and negotiated groups for each target. RSA and elliptic-curve certificates/key exchanges may be present. Bearer tokens authorize anyone holding them. Keep them out of logs and bundles. |
| PostgreSQL | Npgsql `VerifyFull` for remote TCP, with SCRAM-SHA-256 policy in the portable source. Plaintext mode restricted to loopback. Legacy and portable identity/authentication paths are distinct. | Obtain verified TLS versions, certificate algorithms, negotiated groups and trust roots. SCRAM authenticates the database login pathway covered by policy. It supplies no transport encryption by itself. |
| Optional C local chat | Literal loopback HTTP with no redirects or proxies in the adapter. Deployment must establish local runtime isolation. | Plaintext prompts and responses rely on the local trust boundary. Remote use and classes requiring encrypted transport remain held. |
| Codex | Local process stdio and delegated CLI control of upstream transport. | Local stdio has no application-layer encryption. Upstream versions, groups and provider handling are unknown. Local backend support cannot establish provider guarantees. |
| Context and persisted evidence | Local files and database storage depend on host/storage controls. SHA-256 binds migrations and protected change content. Git object identities use SHA-1 in the current approval protocol. | Hashes support integrity comparison. They provide no secrecy or independent identity proof. Preserve existing digests. No project-owned at-rest encryption format is introduced. |
| Credential backends | Purpose-bound Keychain or mounted/runtime injection as configured. G supports environment or redirected stdin. | OS isolation, unattended access and backup encryption depend on deployment. Avoid long-lived credential copies and keep signing material out of the repository. |
| Personal sender proof (disabled) | Versioned ES256 envelope over a canonical payload, verified against one pinned P-256 key. [Format](../implementation/personal-sender-proof-v1.md) | Signed by the guard and checked by the sender, offline tests only. Nothing installs them yet. The algorithm is fixed by version 1; another mechanism needs a new version. |
| Owner approval for ChatGPT (not in use) | ES256 over a canonical, versioned challenge, with a Secure Enclave P-256 key used only for these approvals. [Format](../implementation/personal-owner-approval-v1.md) | The guard accepts these approvals, offline tests only. No key is installed. The algorithm is fixed by version 1; another mechanism needs a new version. |
| Reviews, releases and future distributed agents | GitHub account identities, review scope and check App authentication. Separate release signer and provenance policy pending. No distributed agent protocol yet. | Verify publisher identities separately. Document signing and verifier algorithm and trust roots before claiming artifact authenticity. |

Classical public-key exchanges on a recorded transport may expose long-lived
repository text, prompts and evidence to later decryption. Prioritize data
with confidentiality lifetimes that outlast current keys. Restrict disclosure
to approved recipients and paths. RSA and ECC signature dependencies also
need a migration plan for future forgery risk. Local plaintext and access
control gaps require separate treatment.

Evaluate ML-KEM for key establishment, ML-DSA and SLH-DSA for signatures and
standardized hybrid TLS for transports, under ADR 0020. V09's approved
native hybrid selector verified TLS 1.3 with X25519MLKEM768 on its tested
path. Each deployment still needs its own runtime and OS versions,
cryptographic backend, peer and trust chain, selected groups and signature
algorithms, and refusal below the configured floor.
For a deployment that mandates an unconfirmed mechanism, hold that path
until the control is verified. Preserve compatible classical deployments
within their approved policy.

For rotation, inventory consumers and grant owners; stage new trust and
certificate material privately; verify the new configuration in isolation;
replace service identity material and restart affected processes as
authorised. Rotate management read/submit tokens independently of the TLS
certificate and restart the worker to load replacements. For PostgreSQL
coordinate trust roots, server identity and purpose-bound login rotations
with both client and server operators. Revoke superseded credentials after
authorised cutover, account for revocation during recovery and retain a
tested rollback that meets the same transport floor. Plan signing format
and key versioning before adding application-owned formats. Existing
migration and protected test checksums remain intact.

[ADR 0020](../adr/0020-cryptographic-agility-and-post-quantum-readiness.md)

## T08 reporting identifiers

Version 1 reporting uses SHA-256 for deterministic stream keys and release fingerprints.
These are deduplication/disclosure identifiers, not encryption, authentication or a
post-quantum claim. Schema and metric versions permit future representation changes.
Existing manifest seals, immutable migration checksums and security providers are
unchanged. Reporting payloads contain structured metadata only.

## V03 provider protocols

Bedrock Signature Version 4 uses the defined SHA-256 payload hash and HMAC-SHA256 signing chain in the Bedrock adapter. Signing receives only the selected credentials and exact regional endpoint. Rotation and expiry belong to the issuing identity. Commercial Responses and ChatGPT credentials use separate purpose-bound records and TLS. The direct subscription enrollment uses OAuth PKCE S256, state and nonce. Its OIDC verifier accepts the documented issuer, audience and RS256 key from the issuer’s pinned JWKS destination, checks expiry and binds refresh to the registered subject and application. Qualified gateway protocols retain versioned ES256 envelopes. The v4 funded native path additionally verifies independently signed mandates and final charges against a distinct assessment-bound P-256 public key. Private TLS roots are scoped to one assessed endpoint, alongside hostname, chain, EKU and leaf pin checks. Expired, unknown and mismatched parameters deny use. No new post-quantum assurance has been established. [Provider verification](../verification/v03-provider-contracts.md)

## Management trust lifecycle

Version 1 policy evaluates key establishment and token signature independently. A strict hybrid requirement accepts explicit hybrid evidence at both required boundaries. RS256 and optional PS256 key identity and padding are pinned by issuer, and runtime trust withdrawal checks issuers, signing key IDs and resolved principals on each new authorization when the supervisor enables the revocation file. New key pins and policy changes use controlled restart. These controls introduce no new cryptographic dependency. The current TLS listener and RSA verifier provide classical evidence. TLS on the actual deployment, issuer interoperability, hybrid negotiation and protection of long-lived data still require qualification. [Configuration and recovery](../configuration.md#identity-policy-and-trust-withdrawal)

V05 management trust distinguishes the algorithm pinned to each key, independently supplied signature and transport evidence, policy version and current issuer/key/principal withdrawal. The optional stock RSA verifier uses maintained runtime primitives. The local fixture demonstrates controlled rotation and rejects a strict policy when only one dimension qualifies. Deployment operators must still determine their approved algorithms, supported peers, confidentiality lifetimes and actual negotiated mechanisms. No platform has a verified post-quantum transport from this work. [Identity evidence](../verification/v05-identity-policy.md)

## V06 discovery and transport qualification

For the local Release managed distribution, `scripts/collect-crypto-inputs.py` captures the SDK's per-project C# language settings, constants, source and generated source, compiler references, resolved dependency manifests and managed build artifacts. It writes a companion digest inventory of each distribution directory and records the discovery scanner and policy hashes. The command requires a clean exact revision, restored projects and a completed Release build. The resulting reference and artifact copies stay under a private external evidence directory. Collect release packages, OS-native dependencies, non-C# sources and runtime capabilities separately for every enabled shipped target. Discovery reports and proposed exceptions require independent review. [Verification and invocation](../verification/v06-implementation-closure.md)

The optional SDK tool `tools/CryptoInventory` reads explicitly selected C# source, managed PE metadata, resolved dependency manifests, the RSA/ECDSA implementation types selected by the runtime, their runtime assembly content digests and capabilities reported by .NET. Run a trusted copy of the scanner against staged inputs. The first three arguments are the staging root, externally controlled policy file and its independently supplied SHA-256 digest. Remaining arguments are relative source, DLL and `project.assets.json` or `.deps.json` paths. Supply all relevant generated sources, compilation references and manifests for the selected build. A successful sample run covers only that input set. The supervisor must independently verify completeness, the scanner binary, its dependencies, its invocation and the time source. An agent controlling those inputs or the host is outside this boundary.

Each finding carries its surface, SHA-256 of the relative path or the runtime identity, mechanism, content digest and source line where applicable. A policy has version 1 and an `exceptions` array of `findingSha256` and UTC `expiresAt` records. An empty array allows inspection and denies any findings. Unresolved compiler errors also deny the scan. Exit 0 requires complete resolution and an unexpired authorization for every finding. Exit 1 indicates outstanding findings or resolution errors. Exit 2 indicates invalid inputs or policy integrity failure. No scanner output includes source excerpts, dependency payloads, exception text or private keys. Relative paths, package identifiers and symbols outside the trusted runtime assemblies use SHA-256 fingerprints. The supervisor can resolve these against its own build inventory. Only framework type references and member names resolved to trusted runtime metadata are displayed directly. The tool covers managed signatures and references. Reflection, native dispatch, conditional compilation variants, backend configuration, certificate validation and negotiated key exchange require separate qualification.

The repository pinned `DrCintas/quantum-safe` at `05c801920dbdb35d419b18c913cd34819fed18fd`. The following upstream files were reviewed on 7 December 2026.

| Path | SHA-256 | Decision |
| --- | --- | --- |
| `skills/quantum-safe/scripts/pqc_scan.py` | `f81d618c9655a315417b466eca0608b1d7e48911e85f2f6eb9dea48a97eeb307` | Source markers can suppress inspection, and text matches cannot resolve a C# alias. Use SDK Roslyn and managed metadata directly. |
| `skills/quantum-safe/scripts/check_tls.sh` | `28f5b9c539f353f74a8cbd7558561feec7ae453c0dd50bbfcee127ab3273fbb1` | Its external OpenSSL probe sets SNI and accepts protocol text without verifying the expected certificate and hostname. Its hybrid success path expects classical fallback. Exercise the product transport and separately deny unsupported strict policy. |
| `LICENSE` | `2860202e2d3a724bcaab234165e777c69607675b620a3cc35cc860ac396b1cdd` | MIT, Copyright (c) 2026 dr_cintas. No upstream implementation or licence text was incorporated or redistributed. |

The scanner resolves the SDK's Roslyn compiler assemblies for local development. Distribution of a built scanner would need the accompanying Microsoft and third-party notices. The Confluxor server and CLI do not reference or ship the scanner.

### PostgreSQL

`CONFLUXOR_MANAGEMENT_DB_TRANSPORT_POLICY` accepts `compatible` (default, TLS 1.2/1.3 on verified connections), `tls13` and `hybrid-required`. Strict hybrid is refused during configuration validation because the current Npgsql/.NET path cannot prove an authenticated negotiated group. A stronger policy on the explicitly plaintext loopback rehearsal also fails closed. For an operator-managed private CA, `CONFLUXOR_MANAGEMENT_DB_CA_FILE` specifies an absolute public root certificate path. Otherwise verified connections retain their default trust configuration. Npgsql performs certificate-chain and hostname verification and requires SCRAM-SHA-256. The operator owns the CA file and its parent directory.

For supervised unattended delivery, select `CONFLUXOR_MANAGEMENT_DB_SECRET_DIRECTORY` and supply only the applicable owner-private `production-runtime` or `test-runtime` mount. The POSIX Worker and portable host share the bounded 4,096-byte reader. Each path component is opened relative to a verified directory descriptor with symlink following disabled. macOS and Linux x64/ARM64 implement this adapter. For Windows SCM, select the separately qualified NTFS backend as described in the Windows runbook. Native Windows execution of the database-secret profile is still pending. Supplying both the mounted directory and the existing `CONFLUXOR_MANAGEMENT_DB_PASSWORD` input is an error. Use the migration identity in its separate process. Rotate a mounted password by replacing the leaf in its protected directory, coordinating the role change and restarting the worker to obtain a fresh pool. Revoke or terminate prior database sessions separately when immediate withdrawal is required.

Qualified inference envelopes can also carry `transportPolicy`. The default or `compatible` permits TLS 1.2 or 1.3. A signed `tls13` value restricts the gateway, and the downstream HTTPS handler of a funded native route, to TLS 1.3. Unsupported requirements including `hybrid-required` fail qualification before registration. The assessment identity binds explicit transport policy, so changing the requirement requires a fresh assessment. Certificate validation still checks the endpoint, chain, server EKU and leaf digest. An authenticated TLS 1.3 session alone supplies no evidence of a hybrid group. On the native macOS ARM64 .NET 10.0.15 backend used in V06, the independent SslStream probe explicitly rejected TLS-1.3-only configuration. The gateway delivered a synthetic request over TLS 1.2 under compatibility policy and delivered no HTTP request under the unavailable strict policy.

### Archive recipient rotation and interrupted migration

Store custodians retain separate recovery-key custody and a trusted record of the source archive digest, the expected plaintext digest, the replacement recipient certificate digest and the archive profile. Suspend archive admission to the migration workspace. Use an owner-only encrypted scratch volume or private memory-backed storage sized for the complete plaintext. Restrict the migration identity to the specific source, staging and destination.

1. Run the existing archive `recover` operation against the source ciphertext using its approved digest and the prior recovery key. Compare the recovered plaintext to the independent expected digest.
2. Run `protect` on the checked staging file with a new destination path and the approved replacement certificate digest. Record the new ciphertext digest outside the archive writer's authority.
3. Restore the replacement ciphertext to a separate private path with the new custodian's key. Compare the recovered digest. Prove the prior key is rejected for the replacement archive. Publish the new archive reference only after these checks. Keep the prior reference and key available for rollback until that cutover.
4. After interruption, resolve which ciphertext reference was actually published and verify the existing files against the custodian's recorded digests. Reuse valid private staging only in an access-controlled recovery session. Use fresh destination names on retry. Remove temporary plaintext under the organization's storage policy. Revoke superseded key access after independent confirmation that the replacement recovery path works. Copies of old ciphertext may remain readable to holders of the old key and require their own retention and access decisions.

The synthetic rotation rehearsal forcibly interrupts the migration process between recovery and re-encryption. It verifies the original ciphertext digest, checks recovered data before continuing, rejects the old key against the replacement, removes the synthetic old key and restores using the replacement key alone. Key withdrawal from organizational KMS or backup replicas still needs deployment-specific authority and qualification.

The V06 synthetic Linux x64 management listener accepted an authenticated X25519MLKEM768 TLS 1.3 handshake on an exclusive hybrid group offer from OpenSSL 3.5.5. This evidence is specific to the tested host, listener and client. Runtime strict policy still denies unsupported adapters where the policy cannot validate or enforce the negotiated group. [Native handshakes](../verification/v06-continuation.md#linux-verification-and-cryptographic-transport)


### Same-connection evidence review

The .NET 10 public SslStream surface exposes socket authentication, protocol, cipher suite, peer certificate and target host, but provides no API returning the TLS 1.3 negotiated named group. The cipher suite alone cannot prove the named group. Npgsql's SSL options callback configures the protocol floor before the authenticated connection and provides no named-group result. The Worker uses an ASP.NET TLS handshake feature for protocol evidence, and its supported HTTP handlers do not expose trusted group evidence. The .NET 10 macOS Network.framework TLS 1.3 opt-in is client-side, and cannot supply evidence for the management listener. Existing strict policies continue to refuse at their applicable boundaries. [SslStream API](https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream?view=net-10.0) · [macOS .NET 10 transport](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/libraries#tls-enhancements)

## Batch 3 transport and distribution review inputs

For TLS 1.3, the cipher suite does not identify the key agreement group. In the current .NET 10 product transport, the public `SslStream` and Kestrel handshake interfaces expose the protocol and cipher suite, but no selected named TLS group. Npgsql's SSL option callback configures the existing stream. macOS Network.framework integration adds client TLS 1.3. The documented security metadata describes protocol version, cipher and peer information. The .NET product adapters have no supported group attestation on their actual connection. Existing classical profiles keep verified chain, hostname, trust root, TLS floor and purpose-specific leaf pins where required. Unsupported mandatory hybrid transport fails closed, including the Windows guest transport that requires explicit classical approval. [SslStream](https://learn.microsoft.com/en-us/dotnet/api/system.net.security.sslstream?view=net-10.0) · [Kestrel TLS feature](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.connections.features.itlshandshakefeature?view=aspnetcore-10.0) · [Npgsql security](https://www.npgsql.org/doc/security?tabs=tabid-1) · [Apple Security metadata](https://developer.apple.com/documentation/network/security-options)

OpenSSL exposes a selected group on the actual `SSL*` when a maintained adapter owns the connection. An external capability probe, a TLS group offer or the historical dedicated Linux peer's observation cannot assert that property for the binding of a different product request. A future adapter must bind the group, authenticated peer and connection used for the operation, including resumption policy. No native crypto binding is added here. [OpenSSL selected group API](https://docs.openssl.org/3.5/man3/SSL_get0_group_name/)

`tools/CryptoInventory/provenance.py` complements the exact Roslyn and managed assembly collector. The independent verifier supplies a version-1 JSON manifest with full Git `revision`, a fixed lower-case `profile`, and explicit `inputs`. Each input has a `surface`, canonical relative `path`, lowercase `sha256` and `provenanceSha256`. The last value binds the external package signature, vendor evidence, locked build receipt or trusted runtime observation selected by the verifier. The collector hashes declared bytes and ZIP/NuGet members without extracting, hides input names behind digests and lists missing surfaces. It verifies the digest supplied separately for the manifest. Exit 0 means all surface labels were supplied and byte-checked. Exit 1 means a surface was missing. Exit 2 means input refusal. Independent approval, exact input completeness and authenticity of the provenance references are separate requirements.

For each release/profile, select the complete compiler inventory and resolved assets/dependency graph, managed and native runtime files, published executable/package files and notices. Include any deployable file-based or legacy tools that are shipped. For Windows capture the installed OpenSSH and CMS OpenSSL binary and vendor package provenance, the isolated guest interpreter and broker script, qualified Docker engine and check image, and the trusted runtime observations on the actual target. Include platform TLS and database dependencies and container base digests in the appropriate target rows. Native binaries, broker/tool behavior and runtime reports still need independent provenance and cryptographic mechanism review. The tool does not load or execute provisioned binaries. No upstream code was incorporated or relicensed under R-SEC-051. The historical 423 findings remain pending; reference-host development scans alone cannot close the exact release inventory.

### Residual migration and transport

The POSIX custody migration command records an independently pinned intent, the exact staged CMS ciphertext and a separately verified receipt. Both recovery keys remain controlled by their designated custodians. The procedure covers the archive formats already supported by CMS. Application authentication, runtime credential custody, TLS policy and backend-specific writer cutovers remain separate. The new native OpenSSL library check measures the selected group on the connection sending its exact synthetic request. Product transport ownership is still pending. [Resume procedure](../deployment/recovery.md#resume-posix-cms-recipient-migration) · [Transport decision](../adr/0046-connection-owned-hybrid-transport.md)

## V06 approved optional transports

The source and dependency input records now include libcurl/OpenSSL and the
Envoy image contract. Native guest SSH provides a separate versioned evidence
input. No PostgreSQL driver changed. Git and indirect network recipients
retain separate qualification obligations. [Distribution inputs](../../deploy/crypto/README.md)
· [Peer boundary coverage](../deployment/v06-approved-mechanisms.md)

## V09 personal session target

Track the implemented local session proof, storage, transport, expiry, withdrawal and origin binding for the exact corrected candidate. [ADR 0049](../adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md) approves the trust boundary, without claiming a particular cryptographic implementation or post-quantum assurance. Keep the historical Secure Enclave registration evidence at its tested packages.

## Current review records

The [distribution inventory](../verification/distribution-inventories.md)
adds exact private ARM64 archive, package and resolved-dependency identities.
Its cryptographic boundary records point to source and artifact inputs for
review. Keep the original compiler, provisioned-tool, and deployed-runtime
evidence separate. An unsupported runtime configuration remains closed
when a required transport or identity property cannot be verified.
