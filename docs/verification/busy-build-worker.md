# Busy Build worker: verification evidence

Issue [#103](https://github.com/Confluxor/confluxor/issues/103), PR [#104](https://github.com/Confluxor/confluxor/pull/104).
Recorded on 30 December 2026. This is offline and local evidence for a change that is in review. It is not release evidence.

## Expected behaviour

The owner decided on 30 December 2026 that a Build may wait while another Build is being verified.

| Point | Builds with stages | Builds without stages (single author) |
| --- | --- | --- |
| Accepted and still executing: 202 with the actual state | `Leased` or `Dispatching`, or the state of the Build while a stage runs | `Leased` or `Dispatching` for the author, `Verifying` for its checks |
| Waiting: persisted, 202 with a waiting state | The job stays `Queued` and keeps its claims | The author is settled. The outstanding checks are recorded, and the reply state is `Queued` |
| Resumes automatically | The pump selects queued jobs | The pump selects due records. A local Build asks again every 2 seconds, `remote-git` every 30 seconds |
| No duplicate Builds, dispatches or charges | Admission and stages have fixed identities | Admission has a fixed identity. The settled author is never dispatched again |
| Survives a restart | The job is in PostgreSQL | The record is in PostgreSQL. It is written before the reply and before the checks start |
| Can be cancelled while it waits | `run cancel` | `run cancel`, under the lock that a running check holds |
| Authority checked again before it resumes | The candidate selection and the full continuation check | The same, and once more in the transaction that records the attempt |

Failed checks and missing permissions stay refusals (422 or 404), and one Build is checked at a time.

The records use the existing table `orchestration.remote_build_verification`. There is no migration.

## Results

Run on Ubuntu 24.04 x64 under WSL2 with .NET SDK 10.0.405. The live tests ran in a disposable
container with PostgreSQL 17.12 and rootless Docker, with the normal time limits and the offline
provider. No live inference and no spending.

### New test

`tests/independent/distribution/V08BusyBuildWorker`: 37 passed, 0 failed, 0 skipped (16 before).
It runs the production catalog, source capture, offline author, Docker backend and check lock over
in-memory records.

The new groups also ran against the unchanged product code of `dc759d7a`. A copy of the test was
adapted only so that it compiles there: an empty declaration of the new interface, the earlier name of
one method, and the earlier reply without a waiting state. Each of the three groups fails there:

- Single author: the Build is accepted, and then "the background worker finishes the waiting version 1
  Build without another request" fails.
- Stock Build with its own contained check: it does not wait.
- Scheduled Build: it does not wait.

### After merging `dev` on 2 January 2027

`dev` at `41fd15c4` was merged into `51c6ede5`. Only `CHANGELOG.md` and `ROADMAP.md` had conflicts, and
both sides were kept. The 37 checks are now registered as `v08-busy-build-worker`, as the owner approved
on 31 December 2026. Same machine and SDK as above, offline only.

| Check | Result |
| --- | --- |
| `scripts/v1_additive.py v08-busy-build-worker` | 37 passed, 0 failed, 0 skipped |
| `scripts/v1_additive.py v1-007-model-json-fence` | 19 passed, 0 failed, 0 skipped |
| `Confluxor.Workflows.Tests` | Passed, 118 s |
| V08 registration, integrity, development profile, regression runner, verification receipts, trusted gate targets | 1, 32, 9, 16, 18 and 39 passed |
| `governance/development.py check --base 41fd15c4 --worktree` | Exit 0, no immutable violations. Protected changes: the registry and the three files of the new test |
| `governance/architecture.py src/Confluxor.Core/Confluxor.Core.csproj` | Exit 0 |
| `Confluxor.slnx` | Exit 0, 15 projects, 6 warnings, 0 errors |

The new test and `Confluxor.Workflows.Tests` first ran from a slow disk and stopped at their time limits
(`OperationCanceledException` and `TaskCanceledException`). The same binaries passed from a memory-backed
folder, the new test in 66 s. The registered run was then repeated from a memory-backed copy of the tree.

AT08, AT10 and the other live tests were not repeated after this merge.

On macOS, a contributor ran `51c6ede5` on an Apple M4 Pro, before this merge: 37 passed, and AT09 passed in
242.8 s. A reviewer also ran the new test (37 passed) and AT10 on a Mac at `51c6ede5`.

### Live tests

| Test | Result |
| --- | --- |
| AT08 | Passed, 188 s |
| AT10 | Passed, 163 s |
| Single-author Build B while Build A is checked, configuration version 1 | 202 `Queued`. B finished 20 and 21 s after A without another `execute` (2 of 2) |
| The same with configuration version 2 | 202 `Queued`. B finished 19 s after A (1 of 1) |
| B cancelled while it waits, versions 1 and 2 | `Cancelled`, then `AlreadyApplied` on the repeat. B was not checked, and a later `execute` answered 422 |
| Worker killed while B waits and A is checked | After the restart both finished without another `execute`, B after 18 s and the interrupted A after its attempt ran out |
| Ledger of every finished B | One dispatch, one attempt, one settlement, nothing held |
| Version 1 on `dc759d7a` | 202 with an empty state. No outcome 59 s after A, and B finished only after a second `execute` |

One earlier version 1 run answered 422 for both Builds, also for A, which had nothing to wait for. It
was the first check after the machine started. A container that only sleeps for one second took 10.7 s
then, and the backend allows 5 s for its cleanup, so a slow cold start is the probable cause. The case
passed in both later runs.

### Existing suites

| Suite | Result |
| --- | --- |
| `Confluxor.Workflows.Tests` | Passed |
| `Confluxor.MemberCredits.Tests` | Passed |
| `v06_docker_ownership.py` | 13 passed |
| Engineering poll, engineering drain, poll faults | 4, 2 and 3 passed |
| Execution recovery, disclosure | 10 and 9 passed |
| CLI, workflow controls | 8 and 27 passed |
| Verification authority, member Build activity | Passed, 16 passed |
| `effect-recheck` | Fails: "A finite UTC instant with microsecond precision is required." |
| `recovery-tracing` | 8 passed, 1 failed: "two active engineering workers cancel pending discovery and unwind readiness" times out |

Both failures are the same on unchanged `dev` (`0d69ded2`) on this machine: `recovery-tracing` in 2 of 2
runs on each side.

### Governance

- `governance/development.py check --base 0d69ded2 --worktree`: exit 0, no immutable violations. The
  three files of the new test are the only protected changes.
- `governance/architecture.py src/Confluxor.Core/Confluxor.Core.csproj`: exit 0.
- Full solution build: `Confluxor.slnx`, exit 0, 15 projects, 0 errors.

## Limits

- The registered test uses in-memory records with the production eligibility rules. The SQL ran in the live test only.
- A check that is already running for a Build without stages cannot be cancelled.
- The run list shows a single-author Build as `Completed` while its checks wait, because its job is the author.
- An imported Build that waits longer than its start window still stops with `ExecutionDeadlineExceeded`.
- Windows, imported GitHub issues, `remote-git` Builds and real model providers were not run. macOS ran only before the merge of 2 January 2027.
- By reading: a `remote-git` Build with a single author whose check is interrupted by a Worker stop is retried, but the engine refuses the same attempt again. This is unchanged from `dev`.
