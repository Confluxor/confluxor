# Milestone G · Draft receipt

Implementation status is a private, unverified working-tree draft. The operator
deferred all builds, restores, tests, linters, verification, probes and
simulations until tomorrow. Projects built by this session: zero. Build and
verification exits, compiler warnings/errors, and passed/failed/skipped counts
are unavailable. Static source and documentation inspection only. No service
was started, no interface bound, and no real credential, database, provider,
spend, Git mutation, external operation or deployment was used. No merge
approval is recorded.

| Criterion | Draft implementation | Remaining evidence |
| --- | --- | --- |
| UI, task submission and status | Dashboard assets, role-gated versioned HTTP handlers, UUID replay, bounded polling | Run the synthetic harness, then separately authorise local HTTPS route and browser checks. |
| Authentication and backend selection | Explicit environment or redirected stdin, bounded startup credential wait, fail closed, distinct read and submit tokens | Test both backends with synthetic credentials. Verify TLS, headers, signer trust, wrong Host rejection and credential injection under the selected service identity. |
| Health, shutdown and restart | Liveness/readiness, shutdown admission gate, bounded worker ticks, single writer, persisted pending and terminal states | Check graceful and forced stops, supervisor restart, single-process ownership and failure recovery on each supported target. |
| Provider and platform independence | No provider or Core dependency changes. ASP.NET Core shared framework used in the optional worker mode. Private Unix state and TLS key checks currently limit management support. | Independence checks, platform matrix and ASP.NET Core runtime redistribution review are deferred. |

Once execution is authorised, run the standalone project
`dotnet run --project tests/Orchestrix.Management.Tests/Orchestrix.Management.Tests.csproj`
and the repository's established offline regression and integrity checks.
The standalone harness calls API handlers directly and uses synthetic tokens
and disposable local state. It starts no listener. HTTP middleware, browser
security, TLS and OS supervisor behavior require separate runtime evidence.
Existing regression counts and protected checks have independent gates.

Protected inputs requiring exact review before merge:

- `src/Orchestrix.Worker/Orchestrix.Worker.csproj` adds the ASP.NET Core
  shared-framework reference for Kestrel, routing and HTTP results.
- `tests/Orchestrix.Management.Tests/Orchestrix.Management.Tests.csproj`
  adds a standalone harness project for framework-backed synthetic API and
  lifecycle checks without editing the existing solution or runners.
  Its sole source file is the additive `tools/OrchestrixHost/tests/MilestoneGChecks.cs`.

Source changes are `src/Orchestrix.Worker/Program.cs` and the five new files in
`src/Orchestrix.Worker/Management/` (Dashboard, ManagementAccess,
ManagementApi, ManagementHost and QueueState). Documentation changes cover
README, roadmap, changelog, canonical context, technical index, configuration,
installation, portable hosting, reference profile, troubleshooting, architecture overview,
diagrams, ADR 0023 and the G implementation and receipt. Redistribution
guidance records the new shared-framework dependency in THIRD-PARTY-NOTICES.
No migration SQL, existing test code, runner or repository policy was edited.

Design decisions include loopback-only HTTPS and instance-wide bearer grants,
a closed operational task, single-writer local persistence, configurable
capacity/polling/TLS floor and separate external supervision. The original
subscription-first and macOS reference defaults are preserved. Provider
execution through B scheduling needs a trusted task resolver plus execution
approval. Remote operations, Windows management, wide platform acceptance,
retention and signed request protocols remain open. I's integrated telemetry
remains separate.
