# ADR 0036 · Engineering recipients, funding and execution authority

Accepted architectural direction by explicit operator clarification during V02.8. Implementation and acceptance are tracked separately in the [milestone ledger](../implementation/milestone-v02-8.md).

An installation may use commercial APIs exclusively, local inference exclusively, subscription entitlements, prepaid capacity or a combination. An organization decides eligible inference recipients and funding policy. The personal native macOS reference profile explicitly prefers subscription-backed Codex. The portable profile starts with inference disabled. Generic evidence-based ranking has no implicit subscription priority. No policy choice grants fallback, funds, model tools or publication rights.

A registration identifies a particular deployable route. Authentication is implemented by its adapter. The hosting and disclosure boundary, execution mode, funding, model identity, preventive capabilities and actual usage have distinct fields and checks. One vendor can have multiple registrations under different contracts. Positive subscription credit use, metered currency, prepaid currency and local occupancy require different evidence. Eligibility for one does not depend on installing or authenticating the others. Exact task-scoped authorization and independently established capability evidence must both be present before an external effect.

The model consumes approved context and returns data. The engine reads immutable Git blobs, validates versioned proposals, runs trusted checks, dispatches independent review, and prepares the sealed candidate. It can re-author once against preserved review findings. Each attempt has its own durable identity and funding; the final verification attempt is local. Verify the exact source, diff, report and approved repository target before any publication. Existing v1 approvals retain their encoding.

The qualified inference profile can compose several independently assessed deployments. Each run has an exact recipient and funding grant. An asymmetric signature authenticates the issuer of a time-bounded qualification. The issuer must have verified the upstream effects, pricing, billing behavior, resource bounds and isolation required by the contract. A signature authenticates evidence provenance. Effective upstream enforcement remains a property of the assessed service. There is no self-qualification option in a task or model response. The gateway protocol is one adapter boundary, not an obligation on native adapters.

A model's instructions, a command's read-only option, a final diff, an endpoint address and a quota snapshot each cover a narrower scope than preventive host or billing enforcement. Delegated agents remain admissible in principle with equivalent independently verified controls. They have no positive stock engineering route here. General arbitrary candidate execution needs separately verified containment and trusted test evidence.

The selectable V06.1 model-review profile independently approves the exact signed gateway payload, model revision and review evidence digest. The Worker verifies current qualification during selection and launch. Public catalogue metadata and scoped custody verification have separate authority. [Qualification declaration](../frontend/v06.1/provider-model-qualification.md)

This decision qualifies earlier subscription-first wording in ADRs 0002, 0007 and 0016, retains the provider-specific decisions in 0003 and 0022, and extends the scheduling, publication and execution designs in 0021, 0029 and 0035. No database migration, strict release rule or historical acceptance receipt changes.

## V09 identity and privilege clarification

The personal platform identity is established locally from the OS account. This neither authenticates a provider or SCM recipient nor qualifies a route or authorizes funds. All deployment models use the shared mediation and accounting path. [ADR 0049](0049-local-first-personal-identity-and-on-demand-privilege-elevation.md)

## Qualified imported Build

Keep the parent verification job on local funding. Its immutable stage graph
commits the combined metered author and review limits, including one
optional revision pair. The scheduler counts that outstanding commitment
against matching monetary and member ceilings in its transaction. Each
child uses the existing per-dispatch reservation and authoritative
settlement. Retain any unresolved child hold when the parent ends. This
uses the existing ledger and qualification formats.
