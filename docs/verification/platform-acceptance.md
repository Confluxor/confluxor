# Platform acceptance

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
The [original platform resume](../../diagnostics/platform-acceptance-20261203T162023Z-495cbd61eb0b/summary.md)
and earlier FAIL receipt are preserved. Raw historical integrity exit 1 remains
separate from exact-approval reconciliation exit 0. Remote integrity App activation
failed before evaluation and remains H's documented enforcement gate.
