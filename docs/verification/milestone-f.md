# Milestone F · Draft receipt

Private, unverified candidate. No build, restore, tests, linters, integrity
or architecture suites, probes, or code simulations were run. No staging,
commit, Git ref change, live inference, credential access, external
operation, spending, deployment or visibility change occurred. Approval
to merge is pending. Inherited candidates and their acceptance remain
outside this phase.

## Deferred acceptance

1. Run `dotnet test tests/Orchestrix.Routing.Tests/Orchestrix.Routing.Tests.csproj -m:1`.
   The authored cases cover reviewed ranking, replay ordering, ties,
   eligibility, subscription funding and stale quota, sparse evidence,
   separate artifact verification, review, cancellation and budgets.
2. Run `dotnet build Orchestrix.slnx -m:1`, `dotnet test Orchestrix.slnx -m:1`
   and the documented portable, independence and integrity checks. Record
   real exit codes, project and diagnostic counts, pass/fail/skip totals
   and supported native platform results. Review exact protected changes
   at merge under the existing approval procedure.
3. Before runtime composition, establish trustworthy route, payload,
   fixture and review provenance, dispatch-time admission, durable
   correlation and independent verification for the allowed environment.
   External operations or provider acceptance require separate
   authorisation. Runtime work must respect the existing E containment gate.

## Protected draft files for exact review at merge

| Path | Reason |
| --- | --- |
| `Orchestrix.slnx` | Include the new suite in ordinary solution regression. |
| `tests/Orchestrix.Routing.Tests/Orchestrix.Routing.Tests.csproj` | Register the independent synthetic executable using the existing offline test pattern. |
| `tests/Orchestrix.Routing.Tests/Program.cs` | Add synthetic fixtures, versioned comparisons, inert registry factories and coordination checks. |

## Phase report

=== PHASE REPORT BEGIN ===

Phase: F
Implementation status: Private draft, execution and protected review pending
Build exit code: Deferred
Projects built: Deferred
Compiler warnings: Deferred
Compiler errors: Deferred
Tests passed: Deferred
Tests failed: Deferred
Tests skipped: Deferred
Verification exit code: Deferred
Git validation: Deferred
Live inference performed: No
External spending: No
Documentation updated: README, roadmap, changelog, canonical context, architecture overview and diagrams, configuration, reference deployment, troubleshooting, ADR 0007, implementation and receipt
Changed files:
- `src/Orchestrix.Core/EvidenceRouting.cs`
- `src/Orchestrix.Core/SyntheticEngineeringCoordination.cs`
- `Orchestrix.slnx`
- `tests/Orchestrix.Routing.Tests/Orchestrix.Routing.Tests.csproj`
- `tests/Orchestrix.Routing.Tests/Program.cs`
- `README.md`, `ROADMAP.md`, `CHANGELOG.md`
- `docs/project-context.md`, `docs/architecture/overview.md`, `docs/architecture/diagrams.md`
- `docs/configuration.md`, `docs/deployment/default-profile.md`, `docs/troubleshooting.md`
- `docs/adr/0007-evidence-based-routing.md`, `docs/implementation/milestone-f.md`, `docs/verification/milestone-f.md`

Key implementation changes: Advisory eligibility and deterministic ranking; bounded synthetic author/reviewer evaluation and independent typed results
Architectural decisions: Require complete comparable fixture coverage and a configurable minimum sample count. Keep subscription-first configurable at library call sites and preserve the native macOS default behaviour. Use staged synthetic submissions and a human review hold. No new provider, platform or package dependency. Existing concrete dependencies stay in their adapters.
Known limitations: Evidence provenance depends on trusted callers. The verifier is trusted and cooperative. Live benchmarking, dispatch composition and durable approval binding remain future integration. Independence checks and platform evidence are deferred.
Remaining blockers: Deferred automated verification and exact protected approval at merge

=== PHASE REPORT END ===
