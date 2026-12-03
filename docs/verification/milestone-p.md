# Milestone P · Offline verification

<!-- BEGIN ORCHESTRIX PLATFORM ACCEPTANCE -->
Platform acceptance: [current evidence](platform-acceptance.md). Verified targets and outstanding native/hosted coverage are listed explicitly; the raw historical audit is retained separately from reconciled exact approvals.
<!-- END ORCHESTRIX PLATFORM ACCEPTANCE -->

<!-- BEGIN ORCHESTRIX P LOCAL READINESS -->

## Milestone P local integration review

The local database, TLS, environment-isolation, mounted-secret, and migration fault-recovery checks have recorded acceptance evidence. The milestone integration batch consolidates those receipts and reruns the existing offline regression. See [Milestone P readiness](milestone-p-readiness.md) for current counts, integrity status and the documented acceptance review. Earlier pending lists below must be read with this newer evidence. This does not declare every platform or external deployment verified.

<!-- END ORCHESTRIX P LOCAL READINESS -->


<!-- BEGIN ORCHESTRIX LOCAL ACCEPTANCE 20261203 -->

## Local acceptance update - 3 December 2026

Default/custom portable PostgreSQL checks, Linux ARM64 application-container checks, and real mounted-secret connection/rotation checks now have scoped acceptance evidence. See [local portable acceptance](local-portable-acceptance.md) for results, preserved failures and remaining gates. This updates earlier pending statements only for those verified scopes; full Milestone P acceptance remains incomplete.

<!-- END ORCHESTRIX LOCAL ACCEPTANCE 20261203 -->


Historical Milestone P checkpoint, 2026-12-03. The conversion runner described
below was subsequently replaced by the approved SDK-project runner. Do not
repeat checkout-source conversion. [Applied recovery and newer stored evidence](../project-context.md#recovery-and-governance-evidence)
do not extend this checkpoint's live scope.

The starting commit was `1365ce36cd84a3e68fda39ebe8262ae89ebf3c22`.
Verification ran on native ARM64 macOS with .NET SDK 10.0.404.

| Verification | Recorded result |
| --- | --- |
| `bash scripts/verify-milestone-offline.sh` before and after shared component changes | Exit 0. Nine solution projects. Build and .NET test exits 0. Zero solution build warnings and errors. 231 application, 87 persistence and 74 PostgreSQL tooling tests passed. |
| `python3 -I -B tests/independent/governance/test_integrity.py` | Exit 0. 30 passed. The accepted protected baseline totals 422 offline tests. |
| `python3 -I -B scripts/check-portable.py tests` | Exit 0. 25 additional named cases passed. The independent test build covered four projects, three from the solution. |
| `python3 -I -B scripts/check-portable.py check` and the three tracked configuration examples | Exit 0. The portable and container settings register zero providers. The reference profile registers disabled Codex. The probe build covered four projects, three from the solution. The container settings were parsed on macOS. |
| Reported totals | 447 tests passed, 0 failed and 0 skipped. The application, persistence and PostgreSQL fixture names matched across the captured regression runs. |
| `python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj` | Exit 0. Core remains free of concrete provider and platform dependencies covered by the check. |
| `python3 -I -B governance/integrity.py --base 1365ce36cd84a3e68fda39ebe8262ae89ebf3c22 --worktree` | Exit 0 with an empty protected-change list. The private CI proposal also passes `git apply --check`. |
| `git diff --check`, `git diff --cached --check`, shell and documentation checks | Exit 0. All 13 existing shell scripts parsed. The new Python runner parsed. README navigation, local links and preserved diagram blocks checked. |
| Native installation baseline | `bash scripts/bootstrap.sh --offline --check` and `bash scripts/doctor.sh --offline` exited 0. The documented worker command logged startup and heartbeat, then returned exit 0 after SIGINT. |
| `docker compose -f deploy/compose.yaml config --quiet` | Exit 0. Static Compose validation only. |

The independent test and startup builds both had zero compiler warnings
and errors. Each final build summary included two `NU1900` warnings when
the NuGet advisory service could not be reached. Package restore used the
existing cache and kept the audit enabled. The advisory refresh remains
unverified. Licence inventory confirms no new NuGet package IDs or versions.
No image download, build, runtime or redistribution evidence was collected.
[Notices](../../THIRD-PARTY-NOTICES.md)

## Byte integrity

| File | Verified SHA-256 |
| --- | --- |
| Apache-2.0 `LICENSE` | `cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30` |
| `1__initial_schemas.sql` | `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8` |
| `2__execution_persistence.sql` | `6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021` |

The root licence matches the operator-recorded official bytes and the
starting Git blob. NOTICE and COPYRIGHT match the starting revision.
[Apache licence text](https://www.apache.org/licenses/LICENSE-2.0.txt)

## Scope and limitations

The independent transport verified static capability discovery, explicit
provider selection, native execution without agent inputs, usage including
unknown versus zero, unsupported and unconfirmed modes, cancellation,
deterministic timeout, result validation, sanitised failure evidence and
policy and budget refusal. Production uses the existing delegated adapter.
The test transport is compiled only by the independent verification entry
point.

The SDK file-based cache was outside the writable sandbox. The portable
runner used the SDK conversion route and a temporary project. One early
SDK first-run attempt printed an HTTPS development certificate notice
alongside a macOS security-framework error. Its certificate-store effect
was unverified. Subsequent commands disabled automatic development
certificate generation. Orchestrix Keychain retrieval was never invoked.

The prior 48 live security assertions and 11 live persistence groups are
historical evidence. This milestone performed no provider inference,
spending, live database connections, credential retrieval from real
Orchestrix stores, or database mutation. Remote PostgreSQL, the new .NET
Keychain reader, Linux and Windows, macOS x64, the hosted CI matrix and
container execution await their own validation.
[Separately authorised live commands](../deployment/orchestrix-identifier-transition.md#separately-authorised-live-acceptance) ·
[Platform targets](../deployment/portable-hosting.md)
