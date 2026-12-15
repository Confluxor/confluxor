# Confluxor V1 - milestone execution pack

**Purpose:** prospective agentic execution specifications for the newly agreed engineering milestone sequence, starting at V08. These are private planning artifacts, not claims that the product has passed any of the specified gates. Public product versions V1–V4 are independent of engineering milestones V08–V13.

## How to use the pack

1. Extract the ZIP at the repository root or extract to a staging directory and copy the supplied `milestones/` files into the repository's `milestones/` folder. The ZIP already contains that folder. Inspect the diff before committing. The `-execution.md` filenames deliberately distinguish these prospective entry points from older milestone plans; preserve historical files and receipts. If a filename already exists, review and reconcile it before replacing anything. Do not delete or overwrite earlier evidence just because numbering changed.
2. Use the actual canonical repository and operating rules. The main agent should first confirm V07 closure and the safe checkpoint for the one-time roadmap update. These files do not authorize external effects, test registration/edits, protected changes, branch deletion, merge, publication or release. Explicit approvals already recorded for the exact scope can be reused. Required owner decisions and test registrations are consolidated rather than requested one by one.
3. Point the main agent to the single entry-point file for the active milestone. Each includes the full mandatory execution contract so that a fresh context does not depend on a previous conversation. Supporting files are referenced using relative paths. The main agent must read applicable repository instructions and referenced inputs, resolve actual symbols/commands, maintain the journal, delegate bounded work and stop at the milestone's exit gate. Do not feed all milestone files into every worker; send bounded packets and relevant contracts instead.
4. For V08, the entry point invokes the one-time roadmap reconciliation and the retained audit. If the one-time update is already accepted, verify its receipt and do not repeat it. Do not begin V08 implementation until V07 is actually closed. For later milestones, verify the previous closure record and reuse only justified evidence.
5. At any pause or context change, resume using the same entry point and the last verified journal checkpoint, not a new wholesale execution. Ask for the current exact candidate, missing approvals and next ready packets. The phase report is the handoff; no automatic release or next milestone.

## Sequence and files

| New milestone | Previous identifier | Entry point | Objective |
|---|---|---|---|
| Preparation | One-time update | [00-roadmap-reconciliation.md](00-roadmap-reconciliation.md) | Reconcile prospective internal +1 mapping, public V2 distributed model, old V2→V3 and V3→V4, website/diagrams and canonical branding. Invoked by V08. |
| V08 | New | [milestone-v08-execution.md](milestone-v08-execution.md) | General-purpose multi-user/multi-project/multi-repository local/remote V1. All A01–A26 and AT01–AT12 tracked. |
| V09 | V08 | [milestone-v09-execution.md](milestone-v09-execution.md) | Actual installed reference-Mac/local deterministic acceptance. |
| V09.1 | V08.1 | [milestone-v09.1-execution.md](milestone-v09.1-execution.md) | Provider engineering and deterministic qualification. |
| V09.2 | V08.2 | [milestone-v09.2-execution.md](milestone-v09.2-execution.md) | Hosted deployment engineering and deterministic qualification. |
| V09.3 | V08.3 | [milestone-v09.3-execution.md](milestone-v09.3-execution.md) | Remediation, security servicing and integrated local verification. |
| V10 | V09 | [milestone-v10-execution.md](milestone-v10-execution.md) | Docs, README/onboarding, website, cleanup, public readiness, SBOM and CBOM. |
| V11 | V10 | [milestone-v11-execution.md](milestone-v11-execution.md) | Strict governance restoration and exact private release-candidate freeze. |
| V12 | V11 | [milestone-v12-execution.md](milestone-v12-execution.md) | Independent cybersecurity assurance, approved remediation, re-freeze and owner release decision packet. |
| V12.1 | New | [milestone-v12.1-execution.md](milestone-v12.1-execution.md) | Consolidated final live deployment and end-to-end acceptance on the exact V12-assessed release candidate. |
| V13 | New | [milestone-v13-execution.md](milestone-v13-execution.md) | Public release and distribution of the approved V1 candidate: production signing/notarization, release artifacts and provenance, mandatory project-managed Homebrew tap, conditional official Homebrew Cask submission, clean installation/upgrade/uninstall, public verification and maintenance handoff. |
| Evidence | Historical, unchanged | [references/v08-read-only-audit.md](references/v08-read-only-audit.md) | Original user-supplied audit, verbatim, at `61e6339b80c46d79b5d0c2368694a5868172d6ae`. |

V06, V06.1, V06.2 and V07 retain their original numbering and historical scopes. No prior receipt, test ID, migration identity or Git history is rewritten by this pack. Public V1 is the simplified architecture, new V2 is fully distributed/hybrid orchestration, V3 retains the previous V2 scope (AI PR gate), and V4 retains previous V3 scope (AI augmentation). The roadmap reconciliation verifies exact former public scopes from actual site source. V2 is deliberately not a V1 implementation dependency.

**Release sequence:** V07 establishes packaging foundations; V10 prepares public documentation and distribution readiness; V11 freezes the exact private release candidate under strict governance; V12 independently assesses that candidate (or its approved re-frozen successor); [V13](milestone-v13-execution.md) executes public release only after V12 and V12.1 closure, exact-candidate approval and separate owner authorization of public effects. A verified project-managed Homebrew tap is mandatory; official upstream Homebrew Cask submission is conditional on eligibility and separate approval, and upstream acceptance is not a closure prerequisite. V13 does not start public product V2 or change package version numbering.

## Suggested main-agent starting instruction

```text
Execute the milestone defined in milestones/milestone-v08-execution.md.
Treat that file as the entry point and read the referenced inputs and applicable canonical repository instructions before any modifications. Use its multi-agent execution contract, dependency gates, approval ledger and independent verification model. Continue autonomously within existing authority; consolidate genuinely required owner decisions, test-registration and external-effect approvals. Preserve evidence, avoid blind retries, and stop at the milestone boundary with the required phase report. Do not merge, publish or start a subsequent milestone without explicit authority.
```

Replace the entry-point filename for the next accepted milestone; do not change the task's meaning. For continuation, use the same entry point plus the retained candidate and journal rather than restart the whole milestone.

## Provenance and constraints

The V08 specification is grounded in the complete owner-supplied static audit and the agreed simplified V1 and future V2 architectures. The audit was read-only: no build, tests, credential access, external effects or repository modifications. Its evidence labels must be resolved to real source paths/symbols in the current checkout. The original audit is included exactly as supplied; no findings or historical milestone references were rewritten.

Audit SHA-256: `a3c81908342fbbc424b5fe13a8f29c477e2c7badc758bbd0752712a19f5cc3e5`.

The existing canonical milestone files, website source, actual operating-rule file locations, current test inventory and exact live configuration were not accessible for direct inspection when this pack was authored. The subsequent milestone specs preserve the known earlier scopes and owner-approved V1 qualification reductions, and provide detailed proposed execution/acceptance contracts. The main agent must reconcile them against the actual canonical records at preflight. No fabricated suite IDs or repository paths are asserted. New plan-level IDs are not registered tests. Recommended owner decisions D01–D06 and proposed registration/test changes need explicit approval where not already recorded. External effects require separate bounded authority. The pack does not alter the repository or the website itself.

These are private development documents, including internal audit findings and execution constraints. Before making the repository public, apply V10's public-surface and historical disclosure review and V13's final disclosure/release gate; do not assume tracked planning/evidence files are automatically safe or intended for public distribution. No credentials are requested in this pack.
