# ADR 0020 - Cryptographic agility and post-quantum readiness

## Status

Accepted architectural principle. Implementation and verification pending.

## Context

Orchestrix coordinates AI inference, engineering workflows, credentials,
persistent execution evidence and potentially sensitive organisational
knowledge across heterogeneous providers and deployment environments.

Future cryptographically relevant quantum computers threaten traditional
public-key cryptography. Long-lived confidential engineering information
may also be exposed to harvest-now, decrypt-later attacks.

Cryptographic dependencies must be upgradeable without fundamental
architectural changes or provider and platform lock-in.

## Decision

Orchestrix will adopt cryptographic agility as a permanent architectural
principle.

Where Orchestrix owns cryptographic operations, it will support:

- Algorithm-independent contracts.
- Versioned cryptographic formats.
- Explicit capability discovery.
- Configurable minimum security requirements.
- Key rotation and cryptographic migration.
- Fail-closed enforcement of mandatory cryptographic policies.
- Prevention of unauthorised algorithm downgrades.
- Maintained, standards-compliant cryptographic implementations.

Evaluate standardised post-quantum algorithms where applicable:

| Algorithm | Standard | Purpose |
| --- | --- | --- |
| ML-KEM | NIST FIPS 203 | Key establishment |
| ML-DSA | NIST FIPS 204 | Digital signatures |
| SLH-DSA | NIST FIPS 205 | Hash-based digital signatures |

Prefer standardised hybrid mechanisms where appropriate and supported.

Cryptographic capability detection must account for the operating system,
runtime, cryptographic backend and external infrastructure.

## Scope

The cryptographic readiness assessment covers:

- Inference provider transport security.
- PostgreSQL transport security.
- Distributed agent authentication and communication.
- Human approval and signature verification.
- Execution evidence integrity and authenticity.
- Credential storage.
- API authentication and transport security.
- Release and software supply-chain signing.

External cryptographic guarantees must not be inferred from local
capability support alone.

## Existing mechanisms

Retain existing SHA-256 migration checksums and test integrity hashes,
PostgreSQL SCRAM-SHA-256 authentication, secure random credential
generation and maintained platform credential stores.

Do not modify immutable migration resources or existing test contracts
solely to introduce post-quantum readiness.

## Alternatives considered

1. Implement post-quantum cryptography immediately.
   Rejected because current requirements do not justify the additional
   implementation complexity or platform compatibility constraints.

2. Ignore post-quantum requirements until migration becomes necessary.
   Rejected because this risks architectural coupling and costly
   retrospective changes.

3. Establish cryptographic agility now and progressively adopt
   standardised mechanisms.
   Accepted.

## Consequences

- Cryptographic decisions remain configurable and capability-aware.
- Platform and provider independence are preserved.
- Future cryptographic migration should require fewer architectural changes.
- Additional verification is required before claiming post-quantum security.
- External providers may constrain end-to-end cryptographic guarantees.
- Classical deployments remain supported unless mandatory policy requires
  stronger guarantees.

## Acceptance

Milestone H must include a Cryptographic Bill of Materials (CBOM),
quantum-risk assessment, capability verification and documented migration
strategy.

No claim of post-quantum resistance is authorised solely by this ADR.

## References

- https://csrc.nist.gov/pubs/fips/203/final
- https://csrc.nist.gov/pubs/fips/204/final
- https://csrc.nist.gov/pubs/fips/205/final

## H inventory draft

The [source-level inventory](../architecture/cryptographic-inventory.md)
records transport boundaries, exposure and proposed rotation and acceptance
steps. Runtime capability, downgrade prevention and negotiation still need
target-specific evidence.

## V1 delivery gates

R-SEC-035–040 and R-T01-003 retain their existing meanings. V06 qualifies the actual transport and rotation boundaries. V07 inventories shipped libraries, V08.1/V08.2 check deployed endpoints, V09 reconciles the artifact CBOM and V10 checks release claims. R-SEC-050/051 govern scanner policy and selectively adapted software. [Scope, upstream provenance and acceptance](../audit/v1-qualification-contracts.md#v06-architecture-and-preventive-prerequisites)

The V06 Windows NTFS archive adapter preserves the versioned CMS AuthEnvelopedData profile and the independent certificate/ciphertext digest checks. It uses an explicit pinned OpenSSL executable from a private qualified installation. Key custody and verified isolated restore remain external operator controls. The CMS profile remains a classical recovery option, separate from negotiated transport policy. [Recovery procedure](../deployment/recovery.md#windows-native-archive-adapter)
