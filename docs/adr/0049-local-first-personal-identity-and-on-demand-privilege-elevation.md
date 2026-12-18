# ADR 0049 · Local-first personal identity and on-demand privilege elevation

**Status:** Accepted by the repository owner for V09. Binding target architecture. Implementation and independent installed verification remain open.

## Decision

> Local-first, frictionless personal usage. Explicit authentication when crossing a trust boundary, not merely because the application has an internal identity model.

A personal local installation establishes a durable internal owner principal from the verified operating system account and installation context. It preserves the same principal across ordinary restarts. Ordinary personal CLI and portal use requires no Confluxor login, registration, biometric challenge, password, external identity service or internet connection for identity establishment. Personal services are private to the host by default. Shared and remote deployments require explicit authentication and retain managed issuer, principal mapping, client scope and current membership checks.

The CLI and portal transparently obtain protected, purpose-scoped sessions from the same trusted Worker. Use OS-verified process identity, protected IPC or an OS-protected local session credential through platform adapters. Bind issuance to the intended account and installation. Authenticate the selected server, protect credentials in custody and in transit, and deny when required proof is unavailable. A loopback connection, claimed username, environment variable or browser origin alone supplies no account proof. Session material must stay out of URLs, command arguments, logs, agent contexts and inference. The browser channel must verify the exact application origin and defend against foreign navigation, arbitrary origin requests, CSRF and credential theft.

The account is the personal trust boundary. Another OS account, an untrusted web origin or a contained agent must be unable to acquire authority through the local session surface. An unrestricted process with the same OS identity may wield that account's authority or compromise its state. The product must document this limitation, keep agent workloads outside the trusted account's credential and IPC boundary, and refuse execution when the selected backend cannot enforce that separation.

Ordinary engineering runs with standard user privileges through the same catalog, exact-intent admission, scheduler, accounting, containment, independent verification, and guarded delivery pipeline used elsewhere. Account identity supplies attribution. Project, source, workspace and effect authority still require their existing policies. Provider and SCM authentication, qualification, funding, publication, exact delivery approval, revocation, audit and recovery keep their separate controls.

## Operations that need elevated OS privileges

Request the native OS authorization mechanism only for an explicitly approved operation that genuinely requires elevated privileges. Use platform adapters for macOS authorization, Linux system authorization or sudo, and Windows UAC. V09 qualifies the reference Mac only. Elevation must bind a fixed operation, target and inputs to current approval, run in the narrowest separate scope and emit auditable evidence. It must never elevate the orchestrator, a general shell or an engineering agent. Administrator credentials remain inside the OS authorization boundary and never enter application-managed storage, agent contexts or inference requests. When no safe delegation is available, refuse the action and provide exact manual instructions. This ADR authorizes no elevated operation and requires no privileged execution broker merely to support ordinary use.

Separate application approval, fresh evidence for a protected owner action and OS administrator elevation. Retain exact rule, scope, exposure, expiry, revocation and acknowledgement requirements for governed exceptions. Account-backed ordinary sessions cannot exercise these reserved authorities by default. Shared and remote owner reauthentication remains explicit under the existing managed policy.

First enrollment of the catalogue-qualified personal subscription receiver is
a closed, ordinary-user Host operation. It verifies the exact installed
receiver and credential without dispatch. Its generation-one journal
cannot satisfy managed provider trust or authorize credential replacement.
The installed Worker keeps the epoch fencing and protected dispatch controls.
[Enrollment procedure](../deployment/personal-managed-engineering.md)

## Supersession and historical scope

This decision supersedes mandatory interactive personal owner authentication and the prohibition on ordinary native personal engineering as prospective defaults. The V07 Secure Enclave enrollment, prompt-assisted sessions and diagnostic-only disposition remain historical accepted behavior with their original packages and receipts. Retire those defaults prospectively. Any optional high-assurance personal mode needs a demonstrated requirement and separate evidence before retention as a supported configuration. V08 fixture identity, exact-intent admission and isolation evidence retain their original scope. The retained V07 profile remains undisturbed.

[ADR 0016](0016-opinionated-defaults-and-architectural-independence.md) retains deployment independence and the reference preference. [ADR 0032](0032-optional-workspace-clients.md) applies explicit issuer authentication to shared and remote clients. The personal clients use protected local sessions. [ADR 0035](0035-governed-engineering-stages.md) and [ADR 0036](0036-engineering-recipients-and-funding.md) retain the shared engineering and independent funding controls. [ADR 0048](0048-operation-bound-exception-eligibility.md) retains its distinct governance eligibility and exact owner approval requirements.

## Acceptance and change control

The [V09 ledger](../../milestones/milestone-v09-execution.md#4-mandatory-acceptance-ledger-v09-f-independent-verifier) owns installed acceptance. Prove fresh frictionless setup, persistent attribution across a restart, transparent CLI and portal sessions, normal deterministic engineering and denied unauthorized access. Verify ordinary user privileges and safe refusal or exact OS authorization at privileged boundaries. Independently verify managed multi-user behavior and protected verification at the installed candidate. Existing protected tests and mandatory registrations require exact approval for changes. Preserve historical receipts and all frozen README paths.
