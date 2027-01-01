# Issue #56: unsynced issue edits, test record

Local checks on the reference Mac, 26 December 2026, on uncommitted changes based on `dev`
commit `e9a9f64589ed1968411a71a01202e28951325d3f`. The integration tests use the real CLI,
Worker, PostgreSQL and publisher with a synthetic GitHub and synthetic AI recipients.
No live inference, no real GitHub effect and no spending.

| Check | Result |
|---|---|
| `test_imported_issue_unsynced_edit.py`, before the fix | 3 tests, all failed: edited issues got 202 and 200 |
| `test_imported_issue_unsynced_edit.py`, after the fix | 6 passed, 0 failed, 0 skipped |
| `test_imported_issue_read_authority.py` | 2 passed, 0 failed, 0 skipped |
| `DurableNativeDraftRecovery` and `DurableDraftEffectRefusal` in `test_qualified_imported_funding.py` | 8 passed, 0 failed |
| `test_imported_issue_isolation.py` from the issue text limit branch | 3 passed, 0 failed |
| WorkSources and Management test projects | Passed |
| Workflows test project | Passed from a copy outside `~/Downloads`. See below |
| GitHub label journey `test_at05_github_trigger_replay` | Passed on the Docker database of the qualified fixture |
| `RemoteSourceDelivery` in `test_execution_journeys.py` | 2 passed, 0 failed, on the same Docker database |
| `source-decisions` and `work-source-invocation` | 7 and 12 passed |
| `T05ExactApprovalChecks` | Passed |
| Portal unit tests, including 3 in `issue-check.unit.ts` | 916 passed, 0 failed |

Before the fix the file had three tests. A slow part of the first became the fourth test,
because the fixture lets an approved push start for 90 seconds only. That fourth test shows
that nothing is blocked needlessly. It was not run alone on the old code.
The fifth test restarts the Worker without its issue sources. Such a Worker disables the stored
sources before it serves requests, so approve and publish already answered 409. The test fails
in a throwaway copy without that step.
The sixth test adds a second Worker on the same database that does have the sources. It enables
them again, and the first Worker then approved and published an edited issue with 202 and 200. The
Worker without sources now answers 503 for imported tasks. Work from a typed prompt is not affected.
In the portal, the two message tests failed before the change.

The Workflows test project writes its files under the folder it starts from. The product refuses
Docker files under `~/Downloads`, because a background Worker cannot answer the macOS file
consent prompt. Unchanged `dev` also fails from such a folder and passes from another one.

## Who may cause the issue read

Before this change every read of a work source needed an active administrator, as the
[invocation record](v06-work-source-invocation.md) states. That rule and its query are unchanged
for every whole-source read. The new check has its own rule, for one issue: the requester owns
the task or is its delegate, and is still a reader of the source. PostgreSQL is asked again
before each request is sent. That record describes its own revision and is not edited here.

| Who asks | One issue behind the task | Another issue | Whole source |
|---|---|---|---|
| Task owner or delegate who is a reader | Allowed | Denied | Denied |
| Administrator who is not a reader | Denied | Denied | Allowed, as before |
| Reader whose task it is not | Denied | Denied | Denied |
| Task owner who is no longer a reader | Denied | Denied | Denied |

Approve and publish answered 409 to each refused person, and no refused request reached the
synthetic GitHub. The test fails in a throwaway copy that lets anyone read, and in one that lets
the owner name another issue. It also fails in one that ignores delegates and in one that forgets
an accepted Build once its synced copy gets old. The routes also refused these people before this
change. No decision about one issue can authorize an import, not even an administrator's.

## Issue reference in the draft, 30 and 31 December 2026

Local checks on the reference Mac, on uncommitted changes based on `ed840e3e`. The same fixtures
were used: no live inference, no real GitHub effect and no spending. The second paragraph of the
draft is now `Refs #<number>`, or `Refs <owner>/<repository>#<number>` when the issue is in another
repository. The reference comes from the imported issue that the last check before the pull request confirmed,
never from generated text. No closing keyword is used.

| Check | Result |
|---|---|
| `test_t05_issue_reference.py`, before the fix | Failed: 4 of its 5 cases had no reference |
| The same test with 11 more cases, before the format check | Failed: 10 malformed names reached the draft |
| `test_t05_issue_reference.py`, after both changes | 1 passed, all 16 cases |
| The two draft tests in `test_imported_issue_unsynced_edit.py`, before the fix | 2 failed: no `Refs #41` or `Refs #42` |
| The test with an issue from another repository, before the fix | Failed: no `Refs team/tracker#41` |
| `test_imported_issue_unsynced_edit.py`, after the fix | 7 passed, 0 failed, 0 skipped |
| `test_imported_issue_read_authority.py` | 2 passed, 0 failed |
| `test_imported_issue_isolation.py` from the issue text limit branch | 3 passed, 0 failed |
| `DurableNativeDraftRecovery` and `DurableDraftEffectRefusal` | 8 passed, 0 failed |
| `TypedNativeOpenFindings` in `test_personal_build_inflight_authority.py` | 1 passed |
| GitHub label journey and `RemoteSourceDelivery` | 1 and 2 passed |
| Five v06 PostgreSQL suites: pilot, publication commit, effect attribution, joined pilot refusals, governance effect | 6 passed, 0 failed |
| `test_t05_boundaries.py` and `test_t05_serialization.py` | Passed |
| WorkSources, Management and Workflows test projects, `scripts/verify.sh` | Passed |

A first version changed the return value of the issue check and failed both tests in
`test_imported_issue_read_authority.py`. The product code was corrected and the expected results of that test
were not changed. It now also shows that a source other than GitHub gives no issue name.
The publisher opens no draft when the issue name is anything but `<owner>/<repository>#<number>`. The
import cannot produce such a name today. Each check also forgets the name that an earlier check
confirmed. No test can show a difference for that, because a failed check already stops the draft.
The text of every issue in `test_imported_issue_unsynced_edit.py` now contains `Fixes #999`, and no
draft repeats it. All results after the fix are from the final code.
Four v06 suites first stopped because the local browser helper was missing. They passed with a working one.

The synthetic GitHub in `remote_scm_fixture.py` compares the draft text with a fixed pattern.
Its pattern now also accepts the optional `Refs #<number>` line. This is a protected test change.

## With `dev` after the issue text limit, 31 December 2026

Local checks on the reference Mac, on the merge with `dev` `7e681bc0`, which contains the issue text
limit. The same fixtures were used: no live inference, no real GitHub effect and no spending. The three new
test files are now registered, and the first four rows ran through `scripts/verify-v02.py --cumulative --only`.

| Check | Result |
|---|---|
| `v08-registration-contract`, before the registration | Failed: it named the three new files |
| `v08-registration-contract`, after it, and `v1-draft-issue-reference` | Passed, the second with 16 cases |
| `v08-imported-issue-unsynced-edit` and `v08-imported-issue-read-authority` | 7 and 2 passed, 0 failed, 0 skipped |
| `v08-imported-issue-isolation` and `v08-imported-issue-text-limit` | 3 and 2 passed, 0 failed, 0 skipped |
| Changed issue, at approval and at publication | Refused with 409 `issue-changed`, no draft |
| Unavailable source, at approval and at publication | Refused with 503 `issue-unavailable`, and a later retry works |
| `DurableNativeDraftRecovery`, `DurableDraftEffectRefusal`, `TypedNativeOpenFindings` | 8 and 1 passed |
| GitHub label journey and `RemoteSourceDelivery` | 1 and 2 passed |
| The five v06 PostgreSQL suites | 6 passed, 0 failed |
| `frontend-v061-static` | 939 cases passed |
| WorkSources, Management and Workflows test projects, `scripts/verify.sh` | Passed |

The rows for a changed issue and an unavailable source are cases inside
`v08-imported-issue-unsynced-edit`. Later `dev` commits up to `ed326731` change macOS
packaging and its guides, and add ChatGPT sign-out and portal sign-in. After merging them, only the quick checks were repeated.
There `frontend-v061-static` sometimes failed while other checks ran beside it, and passed on
repeats. In the run whose output was kept, the failing test was `installation-trust.unit.tsx:75`, which this change does
not touch. Run on its own under load it failed 6 of 200 times on unchanged `dev` and 4 of 200 times here.
On `dev` `ed326731` all 980 portal cases pass here, but the last step of `frontend-v061-static` fails because
the portal is over its 150,000-byte transfer budget: 151,276 bytes here and 151,119 on unchanged `dev`.

## Edit after the draft intent, 1 January 2027

A reviewer found that an edit made after the draft intent was recorded still gave a draft. The
publisher reads the branch, the repository and the target branch once more in that time. The issue is now also
checked right before the draft is requested. Same fixtures, on uncommitted changes based on `fce4b5b8`.

| Check | Result |
|---|---|
| Edit during the last target branch read, before the fix | Failed: 200 and a draft for the old text |
| The same case, after the fix | 409 `issue-changed`, no draft request |
| `v08-imported-issue-unsynced-edit` and `v08-imported-issue-read-authority` | 7 and 2 passed |
| `v08-registration-contract` | Passed, totals unchanged |
| `DurableNativeDraftRecovery` and `DurableDraftEffectRefusal` | 8 passed |
| `test_v06_pilot_postgresql` and `v06_publication_commit_ack_postgresql` | 1 and 2 passed |
| `scripts/verify.sh` | Passed |

The case is part of `test_edit_after_the_branch_push_opens_no_pull_request`, so the number of tests
is the same. Its first retry keeps the edited issue and its second restores it. Both answer 503, and
there is still one branch for the run and no draft.

## Not run

- `T05DraftPublisherChecks` passes its publication scenarios, then stops at its Git part
  because this Mac's Git executable cannot be verified. Unchanged `dev` stops there too.
- The complete cumulative inventory, and any run with a real issue or provider.

## Limits

- The last check is the last step before the pull request is requested. An edit while that request
  is already on its way to GitHub is not noticed.
- A run refused by that last check opens no draft any more, also when the issue could only not be
  read. A retry looks for an existing draft, and the work needs a new Build.
- Jira and synthetic sources still rely on their last sync.
- Drafts from Jira and synthetic sources, and from typed prompts, have no issue reference.
