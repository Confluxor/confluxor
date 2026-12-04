# Milestone I · Private draft receipt

Implementation and synthetic source are present. Automated and live evidence
are deferred by the operator. Builds, test execution, linters, installs,
restores, verification suites and runtime simulations were not invoked.
No exit codes, compiler counts, test counts or Git integrity acceptance
are available. No credentials, provider calls, telemetry deployment, data
export, spending, staging, commits, ref changes, PRs or visibility changes.

## Deferred offline commands

From the checkout after authorization, build the solution with
`dotnet build Orchestrix.slnx -m:1`. Run the synthetic candidate with
`dotnet run --project tests/Orchestrix.Observability.Tests`. Run the repository's
offline regression using `bash scripts/verify.sh` and check exact test names,
counts and exit statuses. Record protected Git validation separately at merge.
The standalone test project requires its explicit command because this draft
leaves solution and runner registration untouched. Validate G's focused test
harness and HTTPS dashboard locally with synthetic credentials only after
operator approval. Exercise denied access, status sampling and disabled route
behavior. Compare the native reference and supported target matrix against
the protocol in ADR 0024. No timing, threshold, licensing or backend verdict
has been established.

## Protected changes for review at merge

- `src/Orchestrix.Worker/Orchestrix.Worker.csproj` adds the existing Core project
  reference so the G adapter uses the same journal and schema as B/F projections.
- `tests/Orchestrix.Observability.Tests/Orchestrix.Observability.Tests.csproj`
  adds a standalone synthetic harness with a Core reference and zero external
  packages. `tests/Orchestrix.Observability.Tests/Program.cs` adds the harness
  entry point and synthetic cases. Their initial admission needs exact review.

Existing test sources, fixtures, registration, migration SQL and repository
policy were preserved. Independent review, build, regression, licence and
target checks remain pending. Later deployment, external export and backend
adoption require separate operator authority.

## Architectural independence

The candidate introduces no concrete provider or platform dependency in Core
and adds no package. It retains G's existing local HTTPS and Unix-only state
boundary. Optional management journal settings have explicit retention and
capacity and no automatic activation. Subscription-first reference and
heartbeat behavior remain unchanged. Automated independence checks are
deferred. ADRs 0004, 0007, 0016, 0020, 0021 and 0023 informed the scope. ADR 0024
records the new decisions. The roadmap, README, architecture overview and
diagrams, configuration, portable hosting, troubleshooting, changelog and
canonical context reflect the draft limits.

## Changed files

- Core: `src/Orchestrix.Core/Observability/EvidenceProjection.cs`,
  `src/Orchestrix.Core/Observability/TelemetryJournal.cs`,
  `src/Orchestrix.Core/Observability/Evaluation.cs`.
- Worker: `src/Orchestrix.Worker/Management/ManagementHost.cs`,
  `src/Orchestrix.Worker/Management/ManagementTelemetry.cs`,
  `src/Orchestrix.Worker/Management/Dashboard.cs`,
  `src/Orchestrix.Worker/Orchestrix.Worker.csproj`.
- Tests: `tests/Orchestrix.Observability.Tests/Program.cs`,
  `tests/Orchestrix.Observability.Tests/Orchestrix.Observability.Tests.csproj`.
- Documentation: `README.md`, `ROADMAP.md`, `CHANGELOG.md`, `docs/README.md`,
  `docs/project-context.md`, `docs/configuration.md`, `docs/troubleshooting.md`,
  `docs/architecture/overview.md`, `docs/architecture/diagrams.md`,
  `docs/deployment/portable-hosting.md`, `docs/adr/0024-observability-instruments.md`,
  `docs/implementation/milestone-i.md`, `docs/verification/milestone-i.md`.
