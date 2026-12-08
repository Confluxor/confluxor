# V11 · Mandatory independent cybersecurity assurance

The owner has obtained Daybreak access and made V11 the final mandatory
milestone before public V1. This decision supersedes the earlier conditional,
post-publication plan. Assessment execution remains pending.

## Entry and authority

V10 restores strict development governance and independently verifies
deterministic enforcement. It freezes the private release candidate and its
distribution artifacts. V10 does not publish source or artifacts.

V11 assesses the complete frozen candidate. Record the full commit, Git tree,
artifact and manifest digests, signed provenance, dependency and cryptographic
inventories, configuration and target environment before starting. Inventory
assets, trust boundaries, roles, entry points, privileged operations, data
flows, external effects and attack surfaces in the candidate threat model.

Validate Daybreak access, supported assessment capability, private-repository
scope, data handling and permitted activities before any use. Each external
assessment or transfer requires explicit owner authority. Daybreak receipts
are assessment evidence. Independent reviewers validate findings and
re-verification, and organisationally independent people retain governance,
approval and custody authority. Keep the required deterministic, native, live
and supply-chain evidence in their existing registers.

Protected-test rules, immutable migrations and deterministic enforcement
remain binding during assessment and remediation. Daybreak participation
does not establish certification, accreditation or official OpenAI
endorsement.

## Assessment scope

| Area | Scope |
| --- | --- |
| Governance | Circumvention, tampering, independent enforcement, exceptions, evidence and release authority |
| Identity | Tenant isolation, privilege escalation, revocation, credential lifecycle and disclosure |
| Financial integrity | Quota, reservation, spending, concurrent accounting and settlement |
| Containment | Filesystem, process, network, delegated execution, untrusted inputs and native profiles |
| Credentials and cryptography | Custody, rotation, transport, integrity and downgrade resistance |
| Recovery and publication | Crash and restart, uncertain effects, evidence, exact approval, backup and draft integrity |
| Supply chain and distribution | Dependencies, licences, build provenance, SBOM, CBOM, packaging and shipped artifacts |
| Clients and observability | Management API, engineer CLI, portal, diagnostic disclosure and retention |

## Acceptance

1. Run the authorised Daybreak assessment and independent review against the full candidate. Record scope, coverage and limitations.
2. Independently validate findings and assign severity, affected controls and remediation. Resolve every Critical or High finding and every foundational governance violation regardless of severity. Medium and Low findings require a documented, independently reviewed disposition.
3. Remediate confirmed findings and independently re-verify the resulting exact candidate. Affected prior acceptance evidence becomes invalid until the relevant checks are rerun. Repeat affected correctness and performance regression, including applicable R-OBS-026 evidence, and assess any new exposure introduced by the remediation.
4. Resolve both private-integration exceptions before public release. Establish definitive Object Lock attribution and organisationally independent custody. Retain their exact evidence and required independent authority.
5. Record final candidate identities, the completed threat model, findings and dispositions, remediation and independent retest receipts, affected acceptance and performance receipts, and evidence for all earlier mandatory gates.
6. Obtain explicit owner approval for public V1 on that exact evidence-bound candidate before changing visibility or publishing source or artifacts.

The 248 canonical requirements, 39 V06 assignments and existing acceptance
and protected registration mechanisms continue to apply. This roadmap decision
adds a release milestone and does not alter the V06 tally.
