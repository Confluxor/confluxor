# T05 - Review and explicit draft publication

## Candidate review

An authenticated user with the `workflow:review` scope can request
`GET /api/v1/workspaces/{workspace}/backlog/{task}/runs/{run}/candidate/review`.
The service checks current task authority, the original Build requester, the
task revision and the repositories allowed by the current server plan. The
accepted candidate must belong to a completed run with terminal settlement
evidence. The response uses `Cache-Control: no-store`.

The response contains the existing candidate evidence (base revisions, changed
paths, digest, checks and risks) and the ordered changes. Each entry has a path
and nullable before/after versions. Null means absent; an empty UTF-8 string
represents an existing empty file. Binary versions use base64. Failed checks
remain visible for investigation.

The engine-owned file store writes the canonical v1 diff before storing
metadata. The scheduler accepts the metadata reference only after the final
lease check. Review verifies the diff against the accepted SHA-256. A
metadata-only historical run can still return its metadata. Missing or corrupt
review bytes return 404. A missing user scope returns 401.

## Exact draft approval

Use the same run route with `GET .../candidate/publication` to request the
manifest and its SHA-256 digest. The server checks the authenticated
`workflow:approve-publication` user, current task and membership, explicit
reviewer grant, applicable Build policy, required checks and fresh prerequisite
evidence. The manifest binds workspace, work item, revision, reviewer, accepted
Build evidence, checks and report, repository identity, target branch, base
commit and candidate commit. Viewing the manifest does not enqueue work.

Trusted host composition can inject `LocalGitReviewBindings` with an absolute
Git executable and per-workspace repository mappings. Point each mapping at a
private, engine-managed bare mirror, with a stable repository ID, repository
name, allowed target branch and reviewer IDs. The trusted materializer must
supply the base under `refs/heads/<target>` and the candidate under
`refs/orchestrix/candidates/<run GUID without hyphens>`. The reader checks
the candidate has exactly the pinned base as its sole parent and compares the
full Git change against accepted paths and before/after blob IDs. The initial
binding supports one repository and regular files. New files use mode 100644.
Existing file modes must be preserved. Missing or mismatched refs deny
approval. These reads verify local mirror state.

After viewing the exact change, the engineer explicitly posts to
`.../candidate/publication/<digest>/approve` with no body. The server rebuilds
the manifest and checks current eligibility. A stale seal yields 409. The
approval and pending draft intent are one append-only scheduler record,
keyed by the seal. Retrying the same approval returns the same logical intent.
Apply migration 8 (legacy) or 1008 (portable) before enabling approval with
PostgreSQL. Read and insert are the only runtime table privileges.

## Verification

Run the workflow suite and both additive fixtures:

```sh
dotnet run -c Release --project tests/Orchestrix.Workflows.Tests
dotnet run --file tools/OrchestrixHost/tests/T05BuildReviewChecks.cs
dotnet run --file tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs
```

The exact-approval fixture uses a local Git mirror, a synthetic Build, an
in-memory scheduling store and the management route handlers. It checks review
and approval scopes, stale and extra changes, authority expiry and replay.
Local Linux verification exercised SHA-1 and SHA-256 Git repositories. Both
forward migration scripts ran on disposable PostgreSQL 17.6 databases. A
separate legacy-lineage probe exercised the approval handlers with the Npgsql
scheduler, concurrent submissions and replay. After shutdown and reopen there
was exactly one intent with its matching digest. Portable-lineage evidence
covers the migration, persisted read and runtime grants. Hosted GitHub
publication and live deployment remain unverified.

## Remaining T05 work

Connect the trusted materializer and verified mirror freshness to the deployment.
Before any GitHub write, the publisher must recheck current authorisation, live
repository identity and base, the candidate, and the exact approved evidence.
It must reconcile a unique branch and draft PR after cancellation, concurrent
requests, collisions and ambiguous GitHub responses. No publisher is enabled.
