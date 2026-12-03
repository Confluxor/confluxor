# Platform acceptance

Latest batch: [diagnostics/platform-acceptance-20261203T162023Z-495cbd61eb0b/summary.md](../../diagnostics/platform-acceptance-20261203T162023Z-495cbd61eb0b/summary.md)

| Target | Recorded status |
| --- | --- |
| container-linux-amd64 | PASS_REUSED |
| container-linux-arm64 | PASS_REUSED |
| native-Darwin-amd64 | UNAVAILABLE |
| native-Darwin-arm64 | PASS_REUSED |
| native-Linux-amd64 | UNAVAILABLE |
| native-Linux-arm64 | UNAVAILABLE |
| native-Windows-amd64 | UNAVAILABLE |
| native-Windows-arm64 | UNAVAILABLE |

Keychain: both existing test-purpose .NET reads passed interactively on native macOS ARM64, exit 0 each. Production-purpose and unattended access are unverified. Earlier timeout receipts remain unchanged. [Publication acceptance update](milestone-p-publication-readiness.md).
The historical raw integrity exit remains 1. Matching reviewed identities is separate from gate acceptance.
Hosted execution is now authorised, but remaining included Actions capacity is unresolved. Exact admission of the four initial protected files is approved and reconciled. Unexecuted native targets remain open. Linux emulation does not establish native-host support.
This batch does not close P or start B. Completed database evidence was reused.
