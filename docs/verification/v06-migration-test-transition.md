# V06 migration fixture transition

Migrations 15 and 1015 protect the existing security-decision stream on legacy and portable databases. They preserve earlier migration bytes. A fixture that applies the embedded catalog now sees fifteen migrations per lineage. Updating an existing protected fixture requires the owner's explicit session authorization. The changes below are proposed. None has been applied.

| Protected path | Exact proposed change |
| --- | --- |
| `tools/OrchestrixHost/tests/MilestoneP2Checks.cs` | Append 1015 to both expected pending-ID lists in `PortablePlanRejectsUnknownLegacyAndChangedRows` and the committed IDs in `PortableApplyRecordsRealResourcesInTheSameTransaction`. Insert the expected sequence `write, sql:1015, record:1015, commit` ahead of `unlock`. The migration uses the deployment-bound runtime role, preserving `PortableBootstrapAndGrantsUseDistinctHistoryAndBoundRuntime` unchanged. |
| `tools/OrchestrixHost/tests/MilestoneBDatabaseChecks.cs` | Append 15 / 1015 to the two complete lineage sequences. Expect 15 pending, committed and replay-applied rows. Preserve the empty second-commit assertion. |
| `tools/OrchestrixHost/tests/T01MembershipChecks.cs` | Extend both exact ID/name lists with 15 / 1015 named `security_decision_retention`. |
| `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`, `tests/independent/clients/T06JourneyChecks.cs`, `tests/independent/pilot/WorkflowControlChecks.cs` | Check the final eight catalog IDs explicitly as 8 through 15 and 1008 through 1015, preserving the preceding seven exact values. |
| `tests/independent/engineering/Program.cs`, `tests/independent/pilot/T07PostgreSqlJourney.cs` | Expect exactly 15 commits on an empty target. |
| `tests/independent/persistence/test_t05_postgresql.py` | Expect 15 committed on apply and 15 applied on validate, and update its successful diagnostic count. Preserve checksum, replay and other behavioral checks. |
| `tests/independent/persistence/V05Checkouts/Program.cs` | Extend the exact contiguous ID range on fresh application to 15 on both lineages. |
| `tests/independent/persistence/v04-schema-check.mjs` | Expect exactly 15 migrations. Compare catalog drift against stage 15 after all migrations have been applied. Keep the exact historical stage loop, existing rollback/restore probes and prohibited-grant checks. |
| `tests/independent/persistence/v05-runtime-boundary.mjs` | Expect exactly 15 migrations. Pass the nullable row-policy stage flag to the schema query. Exercise the existing 1014-to-1013 reversal at the actual 1014 stage, and then verify runtime acceptance at 1015. Preserve the expected successes and rejections at historical stages. |

A blanket acceptance of additional migrations or replacing fixed expectations with the catalog's own count would remove detection of an unexpected resource. The proposed updates keep the independently specified new tip. Failure of a historical exact-count assertion records a contract transition. A failure involving schema authority, grants, migration drift, or execution order must be diagnosed independently.
