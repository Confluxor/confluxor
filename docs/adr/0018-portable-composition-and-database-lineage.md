# ADR 0018 · Portable composition and database identity lineage

**Status** Accepted for Milestone P. P.2 implements the fresh portable
database lineage and mounted credential option. Local PostgreSQL and six native portable targets have
[scoped acceptance](../verification/milestone-p-closure.md). [ADR 0019](0019-fresh-portable-postgresql-lineage.md)

## Composition

Keep provider selection and the typed settings schema outside Core. The
configuration probe resolves built-in settings, an explicit profile, one
JSON file and named environment overrides. Each provider factory retains
its own declared capabilities and funding. Registry construction is lazy.
The probe exercises composition without provider, credential or database
acquisition. The heartbeat worker and the operator CLIs retain their
existing entry points. [Configuration](../configuration.md)

Carry execution approvals separately from preferences. Host policy
intersects trusted caller grants, caps duration and attempts, and requires
confirmed credit protection for subscription execution. Core retains the
mandatory eligibility, budget and no-fallback checks. Native requests can
omit agent workspace, sandbox and reasoning fields. Explicit sandbox
requirements still require confirmed capabilities. Delegated agent calls
keep the existing input requirements. The test-only native mechanism
exercises the coordinator through an in-process transport. [Execution modes](0010-execution-modes.md)

Keep file-based source entry points for the configuration probe and
independent fixtures. The portable runners build them with a conventional
.NET 10 SDK project and put build outputs in private temporary directories.
The runners use regular project builds, which avoid the SDK file-app cache.
The project declares the compile inputs and references while retaining the
original entry-point directives.
[Milestone P test extensibility](../implementation/milestone-p.md#additive-verification)

## Credentials and PostgreSQL identity

Select credentials explicitly and bind each reference to one of the four
database purposes. Environment references and the read-only legacy
Keychain path have different platform requirements. Mounted files require
host-specific ownership, access and link verification before adoption.

Maintain one validated production and test identity map. The existing
migration lineage accepts the legacy map only. A connection setting cannot
change the assumptions embedded in migrations 1 and 2. Preserve their
original bytes, history and role checks. New identity activation requires
a separate, verified lineage and operator-approved procedures. The
[transition plan](../deployment/orchestrix-identifier-transition.md) records
the compatible routes, required controls and rollback evidence.

## Consequences

The Apple Silicon reference defaults are explicit and configurable.
Core has no new provider, operating-system or processor dependency.
A candidate one-shot container probe and separate database CLI use the same configuration rules.
Commercial or remote execution adapters, task scheduling, service hosting,
remote database operations and cross-platform enforcement require their
own evidence. [Platform verification targets](../deployment/portable-hosting.md)

The approved source restoration and runner correction are now applied. Their
hash comparisons, isolated verification and subsequent local logs are recorded
in the [canonical context](../project-context.md#recovery-and-governance-evidence).
Recovery alone did not establish acceptance; later local and hosted evidence is
consolidated in [P closure](../verification/milestone-p-closure.md).
