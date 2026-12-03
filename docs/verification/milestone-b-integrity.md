# B local exact-approval reconciliation

The operator explicitly approved the exact three-file patch on 3 December 2026:
`a322c45e900c3e2468a384e5883804d42e6293ec7ea60c24decf5632029eec2e`.
All preimages were checked before application, and all postimages and Git modes
were checked afterward. Apply, forward check and reverse check exited 0. Original
filesystem permissions were preserved; Git mode `100644` means nonexecutable and
does not require filesystem permissions to be exactly `0644`.

| Protected path | Before blob at accepted P | Approved after blob | Mode |
| --- | --- | --- | --- |
| `tests/Orchestrix.Persistence.Tests/LivePersistenceVerification.cs` | `7107204f430e87dceed3f4bf609b0bd380ca1f31` | `2fae7b9eb68d408a4f6ddc4a5089a6d53bd460c3` | `100644` |
| `tests/Orchestrix.Persistence.Tests/PostgreSqlRepositoryTests.cs` | `da2d5a8d8a1e6e2285ec760acb1c67e3aaf93cf0` | `1a0d8e9d254811ac53d5d7082bec76065572c8a6` | `100644` |
| `tools/OrchestrixHost/tests/MilestoneP2Checks.cs` | `86143550947b7830532ffd738dc96d63c759b45b` | `4554b880e060f3ca346a963deb59c091a24782d4` | `100644` |

The changes extend the two catalog/event expectations to migrations 3/1003 and
keep the existing A live harness limited to its original migrations through 2.
No existing assertion, checksum, registered test or denial case was removed.
The affected suites passed 87 and 15 tests; full offline regression passed 507.
Counts do not grant approval or substitute for Git identity verification.

**Local reconciliation: exit 0. Raw historical audit: exit 1.** The trusted base
remains `1365ce36cd84a3e68fda39ebe8262ae89ebf3c22` and the reviewed checker remains
`6bed444174c88c36451f895557ce440666e6e05b`. Its current raw comparison has 12 entries:
all ten prior P entries are byte-for-byte preserved, plus the two approved existing
persistence-test changes. `MilestoneP2Checks.cs` was absent at that older base and
qualifies as an additive suite there. The supplemental comparison against accepted
P closure `bda2994d386031d83e3162023910827a366a06e2` detects all three B changes and
also has raw exit 1. Both comparisons and every exact approval must be reconciled;
the supplemental base does not replace or rebaseline historical evidence.

[P's identity ledger](milestone-p-local-integrity.md), all earlier raw audit results,
failed historical receipts, patch packages and approval manifests remain unchanged.
B application, verification and reconciliation receipts are separate local files
under `diagnostics/b-acceptance-20261203T193355Z/`. This sanitized ledger is not a
GitHub-authenticated approval and does not assert remote merge enforcement. The
trusted App's previously documented activation failure remains H's operator gate.

Before each push, compare the selected index/tree to these exact identities and
confirm that no additional protected change or raw diagnostic log is included.
[Full B verification status](milestone-b.md)
