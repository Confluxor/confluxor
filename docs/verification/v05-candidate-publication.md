# V05 candidate integrity and claimed draft recovery

The V05 security work in `7a51b42eafd15a817917365d092d818b2a4b6f69` and `20bab3fb3d5bb0465a33a5b468a7533e9e8111ba` covers local behavior for R-T05-001–004, R-SEC-028 and R-SEC-029–034. These commits were tested in an isolated checkout starting at the integrated V04 revision. Their original commit IDs identify the evidence before stacking on V04.1. Local fixtures exercised synthetic transport and temporary Git repositories. Hosted qualification, the V04.1 dependency and full registered regression remain separate gates.

## Fixed-input evidence

```sh
python3 -I -B scripts/verify-v02.py --only sdk-Workflows --only portable-T05BuildReview --only portable-T05ExactApproval --only portable-T05DraftPublisher --only tests-independent-publication-test_t05_boundaries --only tests-independent-serialization-test_t05_serialization --only tests-independent-clients-test_cli --only tests-independent-clients-test_team_portal
```

All eight selected suites passed on `20bab3fb3d5bb0465a33a5b468a7533e9e8111ba` (exit 0, stable committed inputs). The summary, exact subcommands and per-suite exit codes are in `/private/tmp/orchestrix-v05-identity/diagnostics/v02/verification-uz0dy694/summary.json`. None of the selected suites failed or were unavailable. The portable executables each built seven projects and reported zero errors. Build review reported nine warnings, the publisher four and exact approval six.

| Suite | Evidence |
|---|---|
| Workflows | Existing workflow, scheduling and financial journeys, optional backend command restrictions and authority denial before synthetic launch. |
| T05 Build review | Seventeen checks including exact artifact readback, digest, path handling and review. |
| T05 publisher | Publisher checks passed under SHA-1 and SHA-256 Git object formats with local Git and controlled HTTP. |
| T05 exact approval | Actual route handlers exercise scope, original approver, task, workspace, manifest and membership fences. The interrupted claim fixture keeps missing evidence unresolved. The exact receipt can be observed and persisted once after a local ref moves. A subsequent lookup returns the recorded receipt. |
| CLI and portal | Two Python tests in each suite. The CLI passes the claimed digest unchanged. Portal registration and browser-session contract fixtures exercise workspace changes, scoped actions and the separately entered claimed digest. |
| Publisher boundaries and serialization | One Python test in each suite. Checks include post-claim authority changes, draft-only creation, all-state lookup, lost acknowledgement, explicit branch conflict, denied unauthorized mutation and preserved wire bytes. |

The configured publication adapter remains responsible for matching remote evidence to the complete approved manifest. The API/CLI and portal can recover an existing claim with the current task authority and original active membership revision. The stock adapter needs explicit publication enablement, current reviewer allowlisting and a dedicated credential for external lookups. A changed remote base, conflicting PR or missing authoritative response requires investigation. An uncertain claim has no automatic reset or second create. Authority to approve publication grants no merge or deployment permission. [Recovery procedure](../implementation/milestone-t05.md#claim-exists-but-no-matching-pull-request-is-visible)

Candidate storage and trusted Git parents require deployment-controlled permissions. Direct and transitive Git alternates are denied before the trusted Git process uses the object directory. The tests cover local POSIX handling. Target filesystem aliases, concurrent changes by a process with engine privileges, hosted repository policy and actual credential scopes require deployment qualification. Static source checks remain limited to their configured checks. Arbitrary delegated verification and real Docker containment require independent preventive evidence.

## Interrupted verification

Docker adapter revision `90a898c4b62ba6605b499deac8f0e49b0ba673d6` passed the registered
`--only sdk-Workflows` gate with clean, stable inputs and exit 0. The receipt is
`/private/tmp/orchestrix-v05-identity/diagnostics/v02/verification-dms5jh0z/summary.json`.
Three synthetic cancellation cases covered a valid container ID, a malformed ID and
a missing acknowledgement. Only the valid full ID reached the removal command.
The first fixture setup tried to overwrite its own read-only synthetic executable
and failed with process exit 134. Its receipt is retained at
`diagnostics/v02/verification-rvhfyhha/summary.json`. A separate executable
for interrupted runs corrected fixture setup. No Docker socket was accessed.

## Active identity at publication boundaries

Revision `a7f2b95f8ff42d2a3a23991ccd47516738f9b451` passed all three selected
suites at `/private/tmp/orchestrix-v05-identity/diagnostics/v02/verification-np5x0b5s/summary.json`.
The registered command exited 0 with stable, committed inputs.

```sh
python3 -I -B scripts/verify-v02.py --only portable-T05ExactApproval --only portable-T01Identity --only tests-independent-publication-test_t05_boundaries
```

The actual API handlers denied a synthetic publication that lost issuer trust
immediately before its effect, preserving zero claims and zero effects. They also
withheld the URL after trust withdrawal immediately following an authorized external
observation while retaining the observed receipt. Re-inviting a revoked member no
longer restores access to the earlier review or claim. The exact-approval harness
built seven projects with six warnings and zero errors. The identity harness built
five with zero warnings and zero errors. The publisher boundary unittest passed.
The private development integrity check against integrated V04 exited 0 with zero
immutable violations. This scoped result leaves the native and hosted gates open.
