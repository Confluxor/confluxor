# Milestone P acceptance and publication — 3 December 2026

**P implementation acceptance passed on the published candidate.** The six native
OS/architecture targets and retained local deployment criteria have acceptable
evidence. [Private PR #1](https://github.com/mmeshref/orchestrix/pull/1) remains
unmerged. This documentation publication must receive its own hosted checks
before B branches from its verified tip; earlier CI is not attributed to a new SHA.

## Exact candidate and hosted evidence

- Candidate: `ec082d992aa674f73d1688935cdad83c95cefac1` on `milestone/p-acceptance-20261203`.
- Candidate tree: `4782f3e6639882cdd49ee6ac162b46ec21a8270c`.
- Actual checkout in every job: GitHub test merge `3af733b7777906c18f93ed2e16f9967b5892786a`.
- Verified parents: main `e6420443430e8880272f952968fd78b0869584ff` and the candidate above.
  The test-merge tree is identical to the candidate tree.
- [Offline verification run 47161302133](https://github.com/mmeshref/orchestrix/actions/runs/47161302133):
  all nine jobs succeeded. Executed build/test commands exited 0; nine solution
  projects, zero compiler warnings/errors. The portable checks also built their
  explicit SDK entry point and its three referenced projects. Across this run,
  27 build commands succeeded.

| Runner | Actual .NET RID / process architecture | Passed | Failed | Skipped | Evidence |
| --- | --- | ---: | ---: | ---: | --- |
| `macos-15` | `osx-arm64` / `arm64` | 40 | 0 | 0 | [job](https://github.com/mmeshref/orchestrix/actions/runs/47161302133/job/144449201374) |
| `ubuntu-24.04-arm` | `linux-arm64` / `arm64` | 39 | 0 | 1 | [job](https://github.com/mmeshref/orchestrix/actions/runs/47161302133/job/144449201380) |
| `windows-2025` | `win-x64` / `x64` | 35 | 0 | 5 | [job](https://github.com/mmeshref/orchestrix/actions/runs/47161302133/job/144449201485) |
| `ubuntu-24.04` | `linux-x64` / `x64` | 39 | 0 | 1 | [job](https://github.com/mmeshref/orchestrix/actions/runs/47161302133/job/144449201513) |
| `windows-11-arm` | `win-arm64` / `arm64` | 35 | 0 | 5 | [job](https://github.com/mmeshref/orchestrix/actions/runs/47161302133/job/144449201535) |
| `macos-15-intel` | `osx-x64` / `x64` | 40 | 0 | 0 | [job](https://github.com/mmeshref/orchestrix/actions/runs/47161302133/job/144449201599) |

Every target ran all 25 baseline cases. P.2 ran 15 cases on each macOS target,
14 on each Linux target and 10 on each Windows target. Linux skips the macOS ACL
case. Windows skips five mounted-file runtime cases because that backend is
explicitly unsupported there; its configuration denial test passed. These are
recorded skips, not backend-support claims. Required policy, unavailable-capability,
credential-purpose, TLS and no-fallback denials passed on all six targets.
Portable/default database profiles passed static checks everywhere; both macOS
jobs also checked the original reference profile. No provider was invoked.

The reference regression passed 231 application, 87 persistence and 74 PostgreSQL
script cases. The independent job passed 30 governance, three schema and three
runner-preservation cases. Total hosted executions: **656 passed, 0 failed,
12 skipped**; this includes repeated portable cases across platforms.

## Criterion-to-evidence closure

| Required P criterion | Accepted evidence and boundary |
| --- | --- |
| Provider/platform independence and retrospective audit | Core dependency job passed; the recorded source audit preserves legitimate infrastructure adapters. Native tool-free synthetic execution and delegated Codex fixtures exercise distinct mechanisms through shared contracts. Production native providers remain C work. |
| Typed configuration, composition and mandatory policy | Native six-target suites and configuration probes passed, including unavailable/contradictory controls, purpose crossover, TLS requirements, native/agent mode separation, timeout/cancellation, no fallback and disclosure protection. |
| Original default behaviour | macOS reference profile passed on ARM64 and x64; retained 468-pass local integration and fresh hosted reference regression preserve existing contracts. Defaults remain explicit and configurable. |
| PostgreSQL portability and security | Retained local default/custom fresh identities, migration hash/replay checks, runtime rollback and privilege denial, TLS/SCRAM, environment isolation, interrupted migration 1002 and lost-COMMIT recovery evidence. No production migration. External deployment-specific acceptance remains the operator's gate. |
| Credential boundaries | Real interactive .NET reads of both existing test-purpose Keychain entries exited 0. Retained Linux mounted-secret permission/link denial and fresh-process rotation evidence. Windows rejects unsupported mounted secrets; unattended credentials remain G work. |
| Native and container deployment | Six actual native runner architectures verified above. Linux ARM64/x64 container suites each passed 39 cases with one macOS-only skip. Container x64 used emulation on the reference ARM64 host; hosted Linux x64 now supplies separate native evidence. |
| Protected behavioural integrity | All ten historical differences map to exact approvals and current blobs/modes; local reconciliation exited 0. Historical raw audit exit 1 is retained unchanged. [Exact approval ledger](milestone-p-local-integrity.md). No protected file changed during publication. |
| Private publication and hosted verification | Source candidate and documentation follow-up pushed, remote refs checked, PR opened, all candidate verification jobs passed on the matching tree. Closure publication gets independent checks before B. No merge, main update, public release or visibility change. |

## Remote governance and limits

[Trusted-integrity run 47161302270](https://github.com/mmeshref/orchestrix/actions/runs/47161302270)
failed before evaluation: the App client-ID input was unavailable. This is a
remote activation failure, not a test failure or an integrity PASS. Operator
activation and remote merge enforcement were already assigned to H in
[governance](../governance.md#operator-activation); they remain mandatory before
public release. No credentials, scopes, environment settings or rules were changed.
The PR must not be described as merged or as having passed remote enforcement.

Hosted checks exercise offline fixtures, not live inference or external databases.
External target-network PostgreSQL, production credentials, long-lived pool rotation,
unattended services, Kubernetes, Windows native secret stores, managed containment
and image redistribution/licence review retain their documented gates. These
optional deployments are not newly narrowed P criteria. The accepted P scope is
portable composition/policy, local secured persistence and the verified native/
container targets. No post-quantum security claim is made.

The checkout action emits a Node.js 20 deprecation warning while GitHub runs it
under Node.js 24. Compiler warnings remain zero. Changing its protected pin needs
separate exact approval; the accepted workflow was not modified.

## Evidence preservation and capacity

Authenticated billing showed $12.00 included compute remaining, $0 used, 0 of
0.5 GB storage used, and an existing $0 paid Actions budget. The workflow timeout
estimate was $3.995 at the published standard-runner rates, within the included
allowance. No billing settings changed, purchased minutes or paid inference occurred.
Recheck included capacity before another run. [Rates](https://docs.github.com/en/billing/reference/actions-runner-pricing)
· [Included compute](https://docs.github.com/en/billing/concepts/product-billing/github-actions).

Detailed logs remain ignored under `diagnostics/p-hosted-acceptance-20261203T171939Z/`.
Only this sanitised summary is published.

| Immutable evidence | SHA-256 |
| --- | --- |
| Hosted log archive `offline-47161302133.zip` | `ab10b47e02aa2aed3a018600c641813550d8dc06dce1c5ec0a81e542acd2e1d4` |
| Sanitised `hosted-metadata.json` | `b9df5f9c9074a41f2731d27e7d8d61022701032a8540018cd4de548f1e04e643` |
| Local integration receipt | `99a42e0bea870ad3fa786bf4ff42d9caa6f3fd23cbdce02d083afdf02cec6099` |
| Original platform FAIL receipt (documentation writer only) | `06e53d8c542dab3b418881a1c70a3ecfffce7a8329b27373ed21356e4dcf119a` |
| Successful platform resume | `c55d0577d1757e07ca0e8a71f683fe40658cb436456b1a937fcaad834e336205` |

The retained receipt chain was revalidated without repeating database setup or
successful local suites. A local receipt-assembly syntax error exited 1 before
reading logs; corrected assembly exited 0. This did not affect hosted results.

No new provider/platform dependency, configuration default or architectural
decision was introduced during acceptance. Original defaults and immutable SQL,
licence bytes and approval records are preserved. Independence checks passed;
remaining provider/platform coupling is confined to legitimate optional adapters.
ADRs 0015–0020, README, roadmap, context, configuration, installation, governance,
P implementation, deployment guides, troubleshooting and affected diagrams were
reviewed. Diagram status labels were updated; rendered Mermaid QA was not performed.
