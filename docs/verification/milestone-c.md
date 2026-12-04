# Milestone C · Draft review receipt

| Evidence | Outcome |
| --- | --- |
| Compilation and compiler diagnostics | Deferred. Projects built and compiler counts unavailable. |
| Focused synthetic checks and full offline regression | Deferred. Pass, fail, skip counts and exit codes unavailable. |
| Git integrity, architecture independence checks and diagram rendering | Deferred. |
| Native OS/architecture matrix and Linux container acceptance | Pending. |
| Live inference, deployment, database/credential changes and external spending | None in this draft session. |

After the operator lifts the execution deferral, build and run the additive
`tools/OrchestrixHost/tests/MilestoneCChecks.cs` suite via the existing portable
project, then run `python3 -I -B scripts/check-portable-p2.py` and
`bash scripts/verify-milestone-offline.sh`. Record build and test counts and exit
codes. C's synthetic cases cover lazy registration, capability agreement,
loopback transport settings, safe HTTP/protocol failures, no fallback,
cancellation and deadlines, coordinator accounting, exact zeros and unknown
usage. Durable B settlement against the C adapter and transport behaviour across
the deployment matrix still need execution evidence. Separately authorise any
live runtime or database work and record runtime versions and local containment
evidence before enabling a deployment.

## Exact protected-file review at merge

| File | Reason for change |
| --- | --- |
| `Orchestrix.slnx` | Add the production adapter to solution builds. |
| `src/Orchestrix.Providers.OpenAICompatible/Orchestrix.Providers.OpenAICompatible.csproj` | Add a package-free adapter project and friend access for the additive synthetic checks. |
| `tools/OrchestrixHost/OrchestrixHost.cs` | Reference the adapter and expose explicit one-shot local inference while retaining static check. |
| `tools/OrchestrixHost/projects/PortableEntryPoint.csproj` | Reference the adapter for the existing compiled host and portable suites. |
| `tools/OrchestrixHost/tests/MilestoneP2Checks.cs` | Add the adapter project directive so the existing direct file-app path can still compile shared host composition. |
| `tools/OrchestrixHost/verification/MilestonePChecks.cs` | Add the adapter project directive for the existing direct file-app path. |

Existing assertions, fixtures, runner logic, governance policy, immutable
migration SQL and historical evidence were preserved. The exact protected
changes await operator review and approval at merge. No Git staging, commits,
refs, PRs or publishing actions were taken.

No provider or platform dependency enters Core. The host references one
optional provider project using the existing .NET runtime and package graph.
The adapter depends on the local network namespace and a trusted listener.
Enablement, endpoint, provider ID and duration are configurable. The original
subscription-first and macOS profiles are preserved. Independence checks
await execution. Documentation reviewed includes the original default profile,
provider registry and execution-mode ADRs, ADRs 0016, 0018, 0020 and 0021, B
implementation, test governance and existing startup entry points. Updated
documentation includes the overview, provider architecture, affected diagrams,
configuration, portable hosting, troubleshooting, roadmap, README, context,
changelog and draft ADR 0022.

## Other changed files

- Production and container inputs: `src/Orchestrix.Providers.OpenAICompatible/LoopbackChatProvider.cs`,
  `tools/OrchestrixHost/DatabaseOperations.cs`, `tools/OrchestrixHost/DeploymentConfiguration.cs`,
  `tools/OrchestrixHost/HostComposition.cs`, `deploy/Containerfile`, and `deploy/Containerfile.dockerignore`.
- Additive test: `tools/OrchestrixHost/tests/MilestoneCChecks.cs`.
- Documentation: `README.md`, `ROADMAP.md`, `CHANGELOG.md`, `docs/README.md`,
  `docs/project-context.md`, `docs/configuration.md`, `docs/troubleshooting.md`,
  `docs/deployment/default-profile.md`, `docs/deployment/portable-hosting.md`,
  `docs/architecture/overview.md`, `docs/architecture/providers.md`,
  `docs/architecture/diagrams.md`, `docs/adr/0010-execution-modes.md`,
  `docs/adr/0022-loopback-chat-inference.md`, `docs/implementation/milestone-c.md`,
  and `docs/verification/milestone-c.md`.
