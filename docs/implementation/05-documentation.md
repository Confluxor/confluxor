# Phase 5 · Documentation and reproducibility

> Navigation note: historical source references below are linked to verified Git objects at the legacy paths. This does not update the original evidence or rerun its checks. Unless the exact audit revision is identified, these historical links provide navigation, not proof of the revision tested.

Created the repository guides, implementation history, verification record and seven architecture decisions. The [original bootstrap](https://github.com/Confluxor/confluxor/blob/75835e85cde91b23fcdb295d42ea5ba00b677b2a/bootstrap-orchestrix.sh) is retained as historical scaffolding. The new scripts locate an existing checkout relative to the script path.

- [Bootstrap](../../scripts/bootstrap.sh) installs missing baseline tools on Apple Silicon macOS and verifies tool selection in a fresh zsh. It uses the versioned `dotnet@10` formula when a compatible SDK is missing. Package installation and fresh-shell setup are independent of checkout location.
- [Doctor](../../scripts/doctor.sh) checks the required project manifests and baseline tools, reports sanitised ChatGPT login and PostgreSQL readiness, and detects the optional AWS CLI by executable presence. It returns 1 for required failures.
- [Verification](../../scripts/verify.sh) builds the full solution, forwards build or test command failures, and requires the harness summary to agree with at least 24 distinct passing cases. NuGet restore and auditing use their normal configuration.
- [.gitignore](../../.gitignore) excludes local configuration, discovery output, logs, credentials and build artifacts. The public provider scaffold and explicitly synthetic fixtures are Git candidates.

## Phase 5 evidence

The [Phase 4 results](../verification/phase-04.md) and Phase 5 checks refer to offline fixtures. Live production adapter inference and durable scheduling remain planned.

| Check | Outcome |
| --- | --- |
| `for script in bootstrap-orchestrator.sh scripts/*.sh; do bash -n "$script" \|\| exit; done` | All four scripts passed Bash syntax validation. |
| `bash scripts/bootstrap.sh` on the existing Apple Silicon host | Required tools and fresh zsh checks passed. The dependencies were already present. |
| Bootstrap with fake package tools | Installed only the simulated missing packages in a checkout path with spaces. The rerun requested no additional packages and checkout contents matched. An unsupported OS returned 1. |
| Doctor with fake CLI and PostgreSQL tools | Passing and failing diagnoses returned 0 and 1 respectively. Synthetic account output was suppressed. The readiness probe cleared inherited PostgreSQL credentials and used loopback. |
| `bash scripts/verify.sh` on Apple Silicon macOS with SDK 10.0.404 | Five projects built, with zero compiler warnings and errors. The build and test commands both exited 0. The offline harness ran 24 cases and all passed. This run used an existing NuGet cache. |
| Verification with a fake .NET command | Preserved build and test failure codes and rejected exit 0 with absent or summary-only test output. |
| Documentation and Git candidate review | 24 Markdown documents with 69 checked relative links. Git ignored all 25 representative private and generated paths. The 66 eligible files matched the reviewed filename scope and no common secret pattern matched. The Git index was empty. The review did not open ignored files. |

Actual installation on a clean host and doctor checks against a live login and database were outside this verification run. Package dependencies may need network access on a fresh host. The macOS security library emitted a diagnostic during restore, and the build completed with zero compiler warnings and errors.

## Subsequent independent verification

The host environment doctor passed outside the agent sandbox,
including ChatGPT authentication and PostgreSQL readiness.

Clean-host installation remains unverified.
