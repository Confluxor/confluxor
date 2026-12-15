# Platform acceptance

> **Current V1 sequencing.** V09 stays closed. V09.1–V09.3 retain complete provider, hosted and integrated local engineering acceptance. V10 prepares documentation and supply-chain evidence, V11 restores strict governance and freezes the exact candidate, and V12 independently assesses it. Actual external provider, deployed credential, hosted, publication and final target acceptance formerly described here are mandatory in [V12.1](../../milestones/milestone-v12.1-execution.md) before V13 release. The [transfer matrix](../audit/v12.1-acceptance-transfers.csv) preserves original predicates and evidence scopes. The earlier workstream names and receipt scopes below remain traceable.

## V1 owner disposition, 9 December 2026

The owner closed cross-platform qualification for V1 and accepted the residual risk of platform regressions after the recorded runs. This decision applies to V06 and V06.1, V06.2 through V12, and the public V1 acceptance decision. Retain each receipt's original host, revision, configuration, result and exclusions. Classify the platform obligation as closed by owner risk acceptance. Reserve a current-revision pass for a workload actually run on that revision.

The existing native Windows x64/ARM64, Linux x64/ARM64, Intel macOS and container receipts are sufficient for this disposition. Earlier lists of outstanding platform batches are historical. Do not schedule additional target runs, environments or qualification matrices. A difference between the receipt revision and the current revision alone cannot hold integration or release.

Continue the approved Apple Silicon reference-Mac cumulative run. Preserve platform compatibility and address demonstrated security, correctness or compatibility defects through the ordinary defect process. The practical Mac and EC2 deployment exercises in V12.1 retain their original purposes and operational controls. V09.1 and V09.2 retain their controlled engineering exercises. Independent security assurance, custody, financial integrity, recovery and explicit public-release approval retain their own acceptance criteria.

## Historical execution evidence

P's published candidate passed the six native hosted targets.
[Exact candidate, jobs, counts and criterion-to-evidence closure](milestone-p-closure.md)
records the supported scope. The private PR remains unmerged. The closure commit
must receive its own hosted checks before B starts.

| Target | Evidence | Passed / failed / skipped |
| --- | --- | --- |
| Native macOS ARM64 | Hosted `osx-arm64`; reference regression also passed | 40 / 0 / 0 portable |
| Native macOS x64 | Hosted `osx-x64` | 40 / 0 / 0 |
| Native Linux ARM64 | Hosted `linux-arm64` | 39 / 0 / 1 |
| Native Linux x64 | Hosted `linux-x64` | 39 / 0 / 1 |
| Native Windows ARM64 | Hosted `win-arm64` | 35 / 0 / 5 |
| Native Windows x64 | Hosted `win-x64` | 35 / 0 / 5 |
| Container Linux ARM64 | Retained local receipt | 39 / 0 / 1 |
| Container Linux x64 | Retained local receipt, emulated on ARM64 host | 39 / 0 / 1 |

Linux skips the macOS ACL case. Windows skips unsupported mounted-file runtime
cases while passing the explicit platform-denial check. Windows secret stores
and unattended services remain unverified. Hosted suites use synthetic fixtures;
no live inference or production operation occurred.

Both test-purpose .NET Keychain reads passed interactively, exit 0 each.
Local database, TLS/SCRAM, role isolation and migration-fault evidence was reused.
The original platform resume (private receipt `diagnostics/platform-acceptance-20261203T162023Z-495cbd61eb0b/summary.md`)
and earlier FAIL receipt are preserved. Raw historical integrity exit 1 remains
separate from exact-approval reconciliation exit 0. Remote integrity App activation
failed before evaluation and remains H's documented enforcement gate.
