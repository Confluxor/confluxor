# Milestone E · Draft receipt

Implementation status is private and unverified. Build, restore, test execution,
linters, integrity and architecture suites, and probes were deferred. Build
exit code, project and compiler counts, test results, verification exit code
and Git integrity validation are pending. No live inference, credential
access, external spending, staging, commit, publication or visibility change
occurred. Inherited candidates remain unverified.

## Deferred acceptance

1. Run `dotnet test tests/Orchestrix.ManagedTools.Tests/Orchestrix.ManagedTools.Tests.csproj -m:1`.
   Collect actual exit and pass, fail and skip counts. Cases cover explicit
   grants, logical paths and aliases, unsupported access, synthetic execution,
   immutable inputs, size limits, cancellation and Codex denial before
   acquisition through a synthetic factory.
2. Run `dotnet build Orchestrix.slnx -m:1`, `dotnet test Orchestrix.slnx -m:1`
   and the documented portable, independence and integrity suites. Record
   per-suite counts and exit codes, compiler diagnostics and project totals.
   Record evidence across macOS, Linux and Windows on supported architectures
   and applicable production deployment targets. Review protected inputs at
   merge under the exact approval process.
3. Review snapshot provenance and result handling before composing a consumer.
   Live filesystem access and additional managed or delegated tools require
   preventive containment evidence and explicit enablement. Live verification
   and external operations require separate authorisation.

## Protected review at merge

| Candidate path | Reason |
| --- | --- |
| `Orchestrix.slnx` | Include the additive suite in ordinary solution regression. |
| `tests/Orchestrix.ManagedTools.Tests/Orchestrix.ManagedTools.Tests.csproj` | Register the isolated synthetic executable with the existing offline test pattern. |
| `tests/Orchestrix.ManagedTools.Tests/Program.cs` | Add managed policy and coordinated Codex denial cases with synthetic data and an inert factory. |

Protected draft changes await operator review and approval at merge. Existing
tests, fixtures, policy settings and historical migrations were preserved.

## Candidate inventory and decisions

- Source in `src/Orchestrix.Core/ManagedTools.cs` and the protected additions above.
- Status and architecture in `README.md`, `ROADMAP.md`, `CHANGELOG.md`,
  `docs/project-context.md`, `docs/architecture/overview.md`,
  `docs/architecture/diagrams.md`, `docs/architecture/providers.md` and
  `docs/architecture/platform-portability.md`.
- Policy, operation and deployment guidance in
  `docs/adr/0008-explicit-tool-authorisation.md`,
  `docs/implementation/milestone-e.md`, `docs/configuration.md`,
  `docs/deployment/default-profile.md` and `docs/troubleshooting.md`.
  This receipt records the outstanding evidence.

The draft uses an immutable text projection for read-only inspection and a
fixed synthetic result for execution. Approval is configurable per session at
trusted composition. No provider-specific or platform-specific runtime
dependency or default was introduced. The synthetic regression references
Codex's existing descriptor to confirm the intended gate when tests run.
The original subscription-first macOS profile is preserved. Independence
checks and cross-platform evidence remain pending. Provider coupling stays in
the existing delegated adapter; snapshot selection and handling depend on
trusted host composition.
