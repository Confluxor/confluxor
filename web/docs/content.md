# Content maintenance

The site uses authored guides and a finite navigation allowlist. Product and partner checkouts are input to editorial review only. The static build reads website-owned files and does not import or index the repository documentation directory.

| Input                                  | Authority and update procedure                                                                                                                                                                                                                                                                           |
| -------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `claims.json`                          | Private review inventory. `snapshot:` paths refer to the owner-provided V06 snapshot at `dcf70bbb828b9ea9cdd0004fffb6576071ab81de`; `base:` points to the website starting revision. Owner direction for the single optional Admin/User portal takes precedence over older portal topology descriptions. |
| `product.ts`                           | Feature summaries, providers, platform evidence, architecture dimensions, workflows and roadmap. Check each group against its claim references.                                                                                                                                                          |
| `portal.ts`                            | Owner-supplied V06.1 status, mapped Admin/User journeys, acceptance blockers and shared identity. Update after exact frontend and integrated acceptance.                                                                                                                                                 |
| `guides.ts`                            | Curated operating guidance. Identify scope and authoritative evidence before editing.                                                                                                                                                                                                                    |
| `commands.ts`                          | Documented source command syntax with environment and claim identifier. After V07, separate released package workflows from source checkout commands.                                                                                                                                                    |
| `release-artifacts.json`               | Public download records only. Provide verified commands, immutable artifact identity and SHA-256. Gate all release-dependent links using the publication configuration.                                                                                                                                  |
| `routes.mjs` and `docs-allowlist.json` | Titles, descriptions and locally authored routes. Add only reviewed content. Also reconcile the generated output allowlist.                                                                                                                                                                              |

## Claims and surfaces

| Surface                                            | Review inventory                                                                                                                                           |
| -------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Home and features                                  | `routing`, `providers`, `workflow`, `clarification`, `checks`, `publication`, `accounting`, `security`, `observability`, `recovery`, `outcomes`, `license` |
| Architecture, configuration and deployment choices | `architecture`, `identity`, `portal`, `platform`, `routing`, `accounting`, `observability`, `recovery`                                                     |
| Getting started, installation and CLI              | `source`, `cli`, `platform`, `distribution`, `identity`, `recovery`                                                                                        |
| Portal                                             | `portal`, `identity`, `workflow`, `accounting`, `observability`                                                                                            |
| Security and observability                         | `security`, `crypto`, `checks`, `publication`, `observability`, `drift`, `outcomes`, `recovery`                                                            |
| Roadmap, releases and contribution                 | `distribution`, `portal`, `license` and exact owner release authority                                                                                      |

Implemented evidence is scoped to the referenced paths. Move an item from qualification pending only after the exact relevant evidence is adopted. Confirm V06 Core and V06.1 portal acceptance, V07 packaging, V08 architecture and deterministic verification, V09 installed local acceptance, V09.1 and V09.2 live provider and hosted scope, V10 documentation and inventory reconciliation, V11 release candidate and governance, and V12 assurance before any corresponding publication claim. Keep synthetic results, live provider results and deployment acceptance distinct.

The portal page shows the Admin Overview and User Engineering Workspace rendered by the integrated V06.1 application against isolated synthetic records. Both are captioned as design previews and link to the full 1920 × 1080 images. The preview applies the approved Refined Hybrid colours and wordmark at capture time. Publish only owner-reviewed images and replace them with qualified production captures when available.

## Pre-launch editorial review

The homepage links to the public repository. Keep the caution in PreRelease.astro identical to the root README and leave the launch target unset until confirmed. Public source and contribution guidance are available independently of installer approval. Check the local guide against docs/installation.md and docs/getting-started.md, and compare the Build diagram with docs/architecture/build-lifecycle-current.md. Features, architecture, security and observability retain their scoped evidence labels and diagrams. Configuration and getting started describe deployment choices. Installation, CLI, releases and contributions expose availability and conceptual guidance in the public pre-launch state. The docs index distinguishes pre-launch guides from final product documentation. The portal uses labelled concept illustrations and a separate production-screenshot status. The public roadmap describes planned V1 through V4 capability horizons. Product publication follows engineering V12 and the exact owner release gate. Error pages stay outside search indexing.

A content update must pass the actual public build's file allowlist, canonical and social URL checks, anchor checks, private-content scan and performance budgets. Only independently verified product evidence can change the public claims. Infrastructure configuration, private receipts and identity proposals are maintained outside the public asset tree.

Read-only reconciliation on 9 December 2026 checked the published private main context at `c4088d84b8ce9f28846b138abba3ae5d2a51d727`. It distinguishes implementation, qualification, integration and release approval. No newer public capability or distribution authority was established. The independent integration checkout was left to its owner.

## Roadmap artwork accepted on 10 December 2026

The owner approved the three original compositions with the official Confluxor symbol. V1 carries the pre-launch label and describes external providers enabled by organisation policy. The Features routing diagram has separate approval. Native-resolution links and alternative text accompany the roadmap illustrations. The owner approved a 1,000,000-byte limit per architectural diagram and 3,000,000 bytes for the whole static site. Initial-load limits still apply.

| File in `public/diagrams/` | Pixels   |   Bytes | SHA-256                                                            |
| -------------------------- | -------- | ------: | ------------------------------------------------------------------ |
| `roadmap-v1.png`           | 1752×897 | 649,059 | `d95d5f513b4d34b43c6205626b27644dc54c0b9fb676c61fcc6a3a78cb1fadc2` |
| `roadmap-v2.png`           | 1774×887 | 670,522 | `55b1645ee19716a1809ab07a2040796daa463be32c830d71519d572a3d159e41` |
| `roadmap-v3.png`           | 1752×897 | 677,623 | `02e2a501a9c4c62cab3d4cc4a44904bbb50f77da939f06da1ac3641c510ddc3c` |
