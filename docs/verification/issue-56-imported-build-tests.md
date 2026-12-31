# Issue #56: imported Build test record

Local checks on the reference Mac, 26 December 2026. The product code is commit
`95a03f2d09e9b2b79ebfbbb84580c0344ba38d46`. The isolation tests, the label test, the
registration and this record were added after that commit, without product code changes.
The local integration tests use the real CLI, Worker, PostgreSQL and publisher with a
synthetic GitHub and synthetic AI recipients. No live inference and no spending.

| Check | Kind | Result |
|---|---|---|
| `v08-imported-issue-text-limit` | Local integration | 2 passed, 0 failed, 0 skipped |
| `v08-imported-issue-isolation` | Local integration | 3 passed, 0 failed, 0 skipped |
| `v08-registration-contract` | Offline | 1 passed, 0 failed, 0 skipped |
| Four existing failure classes in `test_qualified_imported_funding.py` | Local integration | 14 passed, 0 failed, 0 skipped |
| Portal unit tests, including 2 in `imported-issue-text-limit.unit.tsx` | Offline | 915 passed, 0 failed |

Run the registered tests with:

```bash
python3 -B scripts/verify-v02.py --cumulative --only v08-imported-issue-isolation --only v08-imported-issue-text-limit
```

They need the local prerequisites of the other qualified journeys, including Docker and
`CONFLUXOR_QUALIFIED_FIXTURE_CUSTODY`.

## Shown to fail without the protection

The text limit test failed before its fix, and the label test failed in a throwaway copy
without the length check. For the isolation tests, checks were removed in
throwaway copies and the tests were run again.

| Removed | Result |
|---|---|
| A run can only be continued for its own issue | Failed |
| A run's issue is checked on read, approve and publish | Failed for each of the three |
| An approval must match the reviewed draft | Failed |
| The issue must match the reviewed text | Failed for approve and for publish |
| Saved code must match its recorded hash | Still passed, because other checks also refuse it |
| The same, plus the saved commit, database and approval checks | Failed for approve |

Publishing altered code was refused in every copy tried, so that step has not been
shown to fail.

## Open

- At this revision, an issue edited on GitHub after the review, but not yet synced, could still
  be approved and published. The fix and its tests are in the
  [unsynced edit record](issue-56-unsynced-issue-edit.md).
- A run with a real issue and provider, and the complete cumulative inventory, were not run.
