# Confluxor

> [!CAUTION]
> **PRE-RELEASE SOFTWARE - ACTIVE DEVELOPMENT**
>
> **Confluxor has not been officially released.** The project is still under active development. Access to the source code is not an indication that the product is release-ready.
>
> Multiple core workflows may be incomplete, unstable or broken, including installation, authentication, AI-assisted engineering execution, verification, pull request publication and deployment. Features, interfaces and configuration may change before release.
>
> **Use Confluxor entirely at your own risk.** Do not rely on this pre-release version for production or critical workflows. If you choose to experiment with it, use an isolated non-production environment, maintain backups and independently verify the results of every operation.

**A governed control plane for engineering work across providers and deployment environments.**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![PostgreSQL 17 reference database](https://img.shields.io/badge/PostgreSQL-17%20reference-4169E1)
[![Confluxor Public License 1.1](https://img.shields.io/badge/licence-Confluxor%20Public%201.1-2D6A4F)](LICENSE)

Confluxor coordinates engineering work through shared policy, execution,
accounting and evidence boundaries. Provider, authentication, hosting,
execution and funding choices remain configurable behind replaceable adapters.

## Table of Contents

- [Start Here](#start-here)
- [Current Status](#current-status)
- [Architecture](#architecture)
- [Providers and Platforms](#providers-and-platforms)
- [Documentation](#documentation)
- [Rules everyone can rely on](#rules-everyone-can-rely-on)
- [Contributing and Security](#contributing-and-security)
- [Licence](#licence)

## Start Here

Personal pre-submit profiles remain visible when the pilot switches to a task-bound Build. Only a profile with an execution policy can start a Build.

Personal imported Builds use separate coordination and provider deadlines.
The integrated source includes an admitted review renewal for a completed author
when a compatible personal grant replaces an expired one. A review that the
native sender verifiably never sent settles at zero use, and an approved
recovery retries it without spending an attempt or creating another run.
A fully closed Host can reconcile that review after the provider credential
expired, but cannot send with it.
It keeps its pinned personal output provisioning while it is closed (C7c).
The installed journeys passed offline; pilot activation remains separate.
See [dedicated sender operation](docs/deployment/dedicated-provider-sender.md#committed-subscription-handoff).

The source repository is public at [Confluxor/confluxor](https://github.com/Confluxor/confluxor). The product is not officially released: no generally available installer or hosted service is implied by source access. Anyone inspecting the source can run the offline configuration check:

```bash
git clone https://github.com/Confluxor/confluxor.git confluxor
cd confluxor
python3 -I -B scripts/check-portable.py check
```

The check requires a stable .NET 10 SDK, version 10.0.300 or later in the
10.0 line. On Windows use `python` in place of `python3`. It builds and runs a
configuration probe using disposable build outputs. It does not connect to a
database, acquire provider credentials or invoke a model. NuGet restore and
package auditing may contact the configured feeds.

This check is for source contributors. It is not a product installation or
deployment procedure. See [developer installation](docs/installation.md) for
the exact supported source-checkout workflows and their limits. For an
approved private installation, follow [the first-task walkthrough](docs/getting-started.md).

## Current Status

V09 local acceptance is closed at commit
`3c3a4f367ce426e0d1c22ced21dfa5b4b3dee8f1` (tree
`7e79d2635660e585d4fc7320b49e9f2ada548b4e`). V09.1 provider engineering,
V09.2 hosted deployment engineering and V09.3 servicing and integrated
local verification are accepted and integrated. Actual deployment, live
provider use and hosted workflows remain mandatory in
[V12.1 - Production Qualification and Live Acceptance](milestones/milestone-v12.1-execution.md), including the Mac and Builvero production pilots. The
[V1 acceptance register](docs/verification/v03-live-acceptance-register.md)
records the outstanding target evidence.

V10 documentation and supply-chain engineering was accepted at its historical candidate. V11 strict-governance and V12 security assurance evidence applies only to the exact earlier assessed tree; subsequent changes need applicable requalification. V12.1 owns outstanding real deployment and provider acceptance, and V13 owns final distribution and release. Source visibility is now public; this does not close those gates. See the [milestone sequence](milestones/00-index.md) and [current status and evidence](docs/current-status.md).

Personal Mac engineering can select separate sender processes under the installation account. Scoped installed fixture and live pilot evidence exists; cumulative qualification of the current candidate and any different deployment remains separate.
[Personal sender lifecycle](docs/deployment/dedicated-provider-sender.md#personal-macos-receivers)

A personal remote profile can verify source and route configuration before
task selection, then bind execution to an exact imported task revision.
[Personal engineering setup](docs/deployment/personal-managed-engineering.md#closed-pre-submit-selection)

The qualified private Qwen route can show verified computation while its full
debit remains held. Imported Build progression still requires final settlement.
[Pending debit evidence](docs/deployment/metered-local-token-accounting.md#pending-debit-evidence)

Imported Builds can name an explicit predecessor. See the [successor workflow](docs/implementation/milestone-v08.md#imported-build-successors).
The personal Mac sender rebind validates canonical lowercase author recovery permits.

Personal Build stage requests and sender permits use compact JSON. A request
over its enforced input limit blocks with `InputLimitExceeded` (forward migration
1058) before any send. A review renewal can carry a completed author forward,
with optional bounded reviewer evidence, and lasts up to the 60-minute lease
maximum. These are verified offline and in installed fixtures. Subsequent live pilot runs exercised selected recovery paths; final pilot acceptance remains open. [Carried-author review renewal](docs/deployment/dedicated-provider-sender.md#request-encoding-and-the-carried-author-review-renewal)

On 25 December 2026, Confluxor generated, independently reviewed and verified a real fix for [Issue #50](https://github.com/Confluxor/confluxor/issues/50). The owner approved and merged [PR #60](https://github.com/Confluxor/confluxor/pull/60). This is concrete evidence of one issue-to-draft-PR journey, not proof that every workflow or final release gate passes. [Issue #56](https://github.com/Confluxor/confluxor/issues/56) remains open for cumulative acceptance. The current source contains CLI help, sealed revision/recovery policies and candidate verification improvements; see the [current Build contract](docs/architecture/build-lifecycle-current.md).

## Architecture

Confluxor keeps one authority boundary for admission, policy, execution,
funding and evidence. Optional clients use the shared service contracts; they
do not acquire provider credentials or make spending and publication decisions
on their own.

```mermaid
flowchart LR
    Client[CLI, portal or API client] --> Service[Confluxor service]
    Source[Approved task and source] --> Service
    Service --> Policy[Authorization and funding policy]
    Policy --> Schedule[Durable scheduler and accounting]
    Schedule --> Worker[Bounded execution and verification]
    Worker --> Review[Candidate and review evidence]
    Review --> Delivery[Local delivery or separately approved draft publication]
```

The [architecture overview](docs/architecture/overview.md) and
[architecture decisions](docs/adr/) contain the detailed contracts. Their
milestone-specific status must be read with each linked verification record.

## Providers and Platforms

The personal subscription Build profile supports [revisioned input limits](docs/deployment/dedicated-provider-sender.md#revising-stored-subscription-input-limits).


The qualified personal ChatGPT Build route supports [opt-in installation
budgets and bounded macOS connection lifetimes](docs/deployment/dedicated-provider-sender.md#personal-imported-build-budgets).

Core contracts do not require a specific provider or operating system. Concrete
providers and platform services are optional adapters selected by deployment
configuration. A configured adapter is not proof of an accepted deployment.

The Codex adapter and a Bedrock protocol component exist in source. Their
current live dispatch, model, region, price and funding limits remain subject
to the applicable provider and deployment evidence. The original personal
reference profile remains subscription-first on native macOS; portable profiles
can choose different eligible providers or no inference. See the
[provider contracts](docs/architecture/providers.md),
[default profile](docs/deployment/default-profile.md) and
[platform evidence](docs/architecture/platform-portability.md).

Dedicated metered routes can count locally when independently qualified for the exact
provider wire contract. The Haiku 5.5 and GPT-OSS 20B Bedrock targets still require
provider evidence. [Local token accounting](docs/deployment/metered-local-token-accounting.md)

## Documentation

The [managed engineering guide](docs/deployment/personal-managed-engineering.md#configure-a-qualified-local-imported-build)
describes imported Build with qualified local, subscription and metered
routes, up to eight sealed revision rounds, and private candidate export. Personal
subscription Build reserves provider tokens for inference and local compute
for verification. The guide includes the offline verifier for personal CLI
Builds and its private, profile-local verifier storage. Scoped live evidence exists for a subscription-backed imported Build; full provider and hosted acceptance remains pending.

- [Current branch, product and release status](docs/current-status.md)
- [Technical documentation index](docs/README.md)
- [Installation and developer verification](docs/installation.md)
- [Configuration](docs/configuration.md)
- [Architecture](docs/architecture/overview.md) and [diagrams](docs/architecture/diagrams.md)
- [Security, governance and contribution](SECURITY.md), [governance](docs/governance.md) and [contribution guide](CONTRIBUTING.md)
- [Roadmap](ROADMAP.md) and [changelog](CHANGELOG.md)
- [Tracked README dispositions](docs/audit/v10-readme-dispositions.md) and [full repository file inventory](docs/audit/v10-repository-inventory.csv)

<!-- confluxor-team:operating-rules -->
## Rules everyone can rely on

These rules describe the intended system. A capability is ready only when its milestone has evidence.

1. **The task owner decides what the work means.** Confluxor checks the ticket, permitted code and reviewed evidence before each dependent step. If a required fact is missing or two sources disagree, it saves its place, asks the owner or their authorised delegate, and waits. Silence is never an answer.
2. **Automation has a boundary.** Analyze explains the work and its risks. Assist guides the engineer through it. Build produces a reviewable change. None of these gives permission to spend outside a limit, widen scope, deploy, or publish.
3. **The same rules apply from every client.** The portal is optional. Engineers can use the CLI, a customer portal or the API. Confluxor owns identity, permissions, execution, accounting and evidence. Ticket text, a display name or a model response cannot grant authority.
4. **Credits and work are traceable.** The system reserves credit before paid work and records actual usage. Unknown costs stay open for reconciliation. The pilot begins with a one-off allowance; an admin can add or revoke unused credit. Personal qualification recovery keeps unresolved token reservations in place while isolating exact expired local occupancy. See [sender recovery](docs/deployment/dedicated-provider-sender.md#personal-qualification-recovery).
5. **A draft is not an accepted change.** An engineer reviews the exact revision and approves draft PR publication separately. Changing the revision invalidates that approval. Checks and human review precede a merge.

6. **Use AI reports for coaching.** Count accepted work, show missing evidence, and distinguish a correct pause from an avoidable gap. Compare like tasks before suggesting changes.

[Read the operating rules, examples and exceptions](docs/operating-rules.md).
<!-- /confluxor-team:operating-rules -->

## Contributing and Security

Follow [CONTRIBUTING.md](CONTRIBUTING.md) and the repository
[agent instructions](AGENTS.md). Use synthetic fixtures for routine checks.
Development approval does not grant authority for live inference, spending,
deployment, publication or public release.

Report vulnerabilities through the [private security process](SECURITY.md#reporting-a-vulnerability).

## Licence

Confluxor Public License 1.1 (`LicenseRef-Confluxor-Public-1.1`) is a source-available licence with Apache-2.0 base terms and overriding eligibility and competing-use conditions. See [LICENSE](LICENSE), [incorporated base terms](docs/legal/LICENSE-BASE.txt), [licensing FAQ](docs/legal/LICENSING-FAQ.md), [contributor agreements](docs/legal/README.md), [NOTICE](NOTICE), [COPYRIGHT](docs/legal/COPYRIGHT) and [third-party notices](THIRD-PARTY-NOTICES.md). Earlier valid grants and third-party licences remain in force. Compliant customer-directed AI inference, including Claude, is permitted; independent reuse or training by an excluded provider is not.

For recovery of a sealed personal Build after source registration changes, see the [personal deployment guide](docs/deployment/personal-managed-engineering.md#recovering-a-sealed-build-after-source-registration-changes).

The [V1 Build lifecycle foundation](docs/verification/build-lifecycle-phase0.md)
describes forward migrations 52 and 1052 and the offline engineering custody
procedure. Installed continuation and publication have separate acceptance gates.
The [Phase 1A verification record](docs/verification/build-lifecycle-phase1a.md)
tracks durable stage and accounting coverage.
[Legacy Build adoption](docs/verification/build-lifecycle-phase1a.md#legacy-author-adoption)
links a new typed successor to a verified completed author while retaining the
old run, uncertain review and financial holds. The explicit action prepares
independent review; it does not send a provider request.
It verifies both sealed source artifacts independently and compares their
content across the predecessor and successor run identities.
The [mixed-history rebind rule](docs/verification/build-lifecycle-phase1a.md#legacy-author-adoption)
also preserves an explicitly listed uncertain reviewer during credential rotation.
It recognizes the inert, source-sealed adopted successor during disabled-sender
rebind while keeping review dispatch subject to its separate authority gate.
A terminal, fully settled Build run is also accepted there; any unsettled or
holding stage, or any reservation, settlement or draft intent of the run, refuses.
So is a cancelled run that the scheduler blocked on a pinned deadline before any
stage existed, and a cancelled run interrupted at a stage whose personal
subscription request is unresolved; that request stays uncertain at its full
assumed ceiling.
After an issue edit, `task assign` re-confirms its local owner against the current
backlog revision ([work-source configuration](docs/configuration.md#work-sources-t02-draft)).
[Build workflow architecture](docs/architecture/overview.md#v1-build-lifecycle-foundation)
describes local verification and how the exact reviewed commit reaches draft approval.
The isolated private pilot retains uncertain historical Build review usage in
its capacity ledger. A pinned local qualification may isolate that expired
review's concurrency occupancy only after the original author is terminally
settled; the original reservation remains held for reconciliation.
Stopped private pilot sender rebinding can retain an expired qualification
that deferred before any claim, dispatch or reservation; its recorded history
is preserved and no uncertain usage is released.
