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

## Remaining T05 work

Pin the reviewed Git candidate commit and target branch, seal the approval
manifest, record exact human approval and durable publication intent, then
create and reconcile a uniquely named branch and draft PR through the scoped
publisher. The review endpoint has no publication authority.

Run the additive review checks with
`dotnet run --file tools/OrchestrixHost/tests/T05BuildReviewChecks.cs` and the
workflow fixtures with
`dotnet run -c Release --project tests/Orchestrix.Workflows.Tests`.
