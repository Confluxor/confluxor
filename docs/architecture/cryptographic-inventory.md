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
| Reviews, releases and future distributed agents | GitHub account identities, review scope and check App authentication. Separate release signer and provenance policy pending. No distributed agent protocol yet. | Verify publisher identities separately. Document signing and verifier algorithm and trust roots before claiming artifact authenticity. |

Classical public-key exchanges on a recorded transport may expose long-lived
repository text, prompts and evidence to later decryption. Prioritize data
with confidentiality lifetimes that outlast current keys. Restrict disclosure
to approved recipients and paths. RSA and ECC signature dependencies also
need a migration plan for future forgery risk. Local plaintext and access
control gaps require separate treatment.

Evaluate ML-KEM for key establishment, ML-DSA and SLH-DSA for signatures and
standardized hybrid TLS for transports, under ADR 0020. No negotiated hybrid
or post-quantum support is established for any target. Record runtime/OS
version, cryptographic backend, peer capability, trust chain, selected
groups and signature algorithms, and rejection below the configured floor.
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
