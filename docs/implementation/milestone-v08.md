# V08 execution and approval record

The owner confirmed V07 closed and authorized V08 continuation from main
`d92fba253d40f572b744f7c01939f014d105e733`. The
[execution specification](../../milestones/milestone-v08-execution.md)
sets the implementation and acceptance gates. The one-time roadmap
candidate reconciles internal V08–V12 and public product V1–V4. The owner
accepted it at `d2a550482c1d22507b82cb5fda45b51e637ff19a`, tree
`bd03028ff90e62fca660808d22247586594ed8b0`. Desktop and mobile website
rendering remain environment-blocked. Applicable visual verification is
required before public website publication.

## Recorded owner approvals

The owner explicitly approved the following in the V08 continuation.
These decisions authorize deterministic private development within the
execution contract.

| Reference | Approved scope |
| --- | --- |
| D01 | Allow personal project creation by eligible authenticated members. Keep shared project administration scoped. Require current Confluxor and SCM authority for the applicable repository effects. Reuse workspace and identity boundaries. |
| D02 | Capture an authorized local directory or ordinary Git source, including tracked staged and unstaged state. Select untracked files explicitly and exclude ignored files by default. Seal source provenance. Keep ordinary execution off the original working directory. Require explicit authorization and conflict checks for guarded apply. |
| D03 | Support authorized GitHub issue commands or configured triggers. Verify actor, repository, project, execution and funding authority. Retain GitHub and Jira synchronization and local manual execution. |
| D04 | Create exact durable run intent on the server from the shared admission path. Bind principal, task revision, project, code profile, baseline, mode, recipient and spending authority. Preserve transactional revalidation, idempotency and reconciliation. |
| D05 | Support authorized file creation, modification, deletion and rename, manifest and dependency changes, and approved builds and tests. Enforce containment, resource, filesystem and network bounds outside the model. Keep protected independent verification and existing bounded workflows. |
| D06 | Configure proportionate retention while preserving protected evidence and uncertain effects. Use existing scheduler, accounting, recovery and artifacts. Require authoritative reconciliation by an authorized mechanism. |
| Website assertion | Update the roadmap block in `web/tests/content/publication.test.mjs` for the approved four public horizons. Check their headings, anchors, execution boundaries and historical image links. Keep publication, privacy and artifact guards. |
| V07 registrations | Reconcile the exact two retained Python fixtures in `scripts/verify-v02.py`. List them and allow explicit selection by their path-derived suite IDs. Preserve historical and default cumulative membership, the fixture bodies and evidence. |

The exact-file inventory now classifies
`tests/independent/distribution/test_installers.py` and
`tests/independent/persistence/test_v07_guardrail_history_postgresql.py`.
They remain selectable as `tests-independent-distribution-test_installers`
and `tests-independent-persistence-test_v07_guardrail_history_postgresql`.
They use the existing focused test runner. Installer test prerequisites
remain the original macOS and Debian tools. Guardrail history requires
disposable PostgreSQL and tests the portable and legacy lineages. The
registration correction does not reopen V07 qualification.

The owner approved the six named V08 registrations in `scripts/verify-v02.py`
and two new fixtures, `tests/independent/v08/test_execution_journeys.py` and
`tests/independent/v08/test_registration.py`. Their approved membership is
eleven journey bodies and one registry body. The historical inventory stays
at 252 definitions, the default reference inventory grows to 260, and the full
listing grows to 262. AT12 remains in the later qualification milestones.

The eighteen specifically identified migration-test changes are approved
only for the exact `36__project_execution.sql` and
`portable.1036__project_execution.sql` pair. Previous migrations and their
checksums stay immutable. Historical assertions retain their pinned scope.
Fresh and upgrade inventory, replay, checksums and scoped authority require
independent verification at the actual current schema. Enduring security
and runtime checks must still exercise that schema.

The README freeze runs through the start of V10. External credentials,
paid inference, cloud operations, hosted writes, deployment, publication
and public release retain their separate authority requirements.

The owner then approved the exact legacy catalog assertion updates in
`PostgreSqlRepositoryTests.cs` and `MilestoneBDatabaseChecks.cs`, and
the legacy cutoff scope in `T05ExactApprovalChecks.cs`,
`T06JourneyChecks.cs` and `WorkflowControlChecks.cs`. The current-head
retention fixture's separate exact count remains outside that approval.

## Project metadata checkpoint

Set `CONFLUXOR_MANAGEMENT_ENGINEERING_PROJECTS=shared-only` to enable project
listing and shared creation by workspace administrators. Select
`personal-and-shared` to also allow eligible members to create personal
projects. Unset the variable to keep the project routes disabled. The stock
management host requires workspace identity, durable response delivery and
the exact project schema and privileges before enabling these routes. Apply
migration 36 or 1036 for the configured PostgreSQL lineage.

In the CLI, select a workspace and run `project list`. Create with
`project create personal|shared NAME OPERATION_UUID` and reuse the operation
UUID after an interrupted response. An exact retry returns the existing
project. Reusing that UUID for a different request conflicts. The signed-in
User console exposes Projects and the deployment's creation policy.
`run cancel TASK RUN` uses the existing engineering cancellation boundary.

Project membership administration, code-profile selection and direct
engineering execution remain open. This slice changes no inference provider,
platform dependency or subscription routing default. AT07 still requires
joined multi-profile execution and independent acceptance evidence.
