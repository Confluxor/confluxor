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

## Publishing and retrying a draft

After approval, the same authorised engineer can POST with an empty body to
`.../candidate/publication/<digest>/publish`. Configure the host with a
`GitHubDraftPublisher`, a trusted bare mirror and a dedicated repository-scoped
credential supplier. Apply migration 9 (legacy) or 1009 (portable) first.
The publisher checks the live GitHub repository ID, base branch SHA and reviewed
candidate. It pushes the pinned commit to `orchestrix/draft/<lowercase digest>`
with an empty expected ref and requests a draft PR against the approved base.

The scheduler commits a unique create claim before the PR request. A returned
or recovered receipt records the PR ID, number, URL and its observed status.
A cancelled request, lost response or worker crash can leave a claim without a
receipt. Retry the same endpoint to search open and closed PRs for the exact
branch and manifest. A retry that sees a claim only reads GitHub. If GitHub
shows no matching PR, the endpoint returns 503 and preserves the claim for
investigation. This includes a worker crash between committing the claim and
sending the POST. A mismatched branch or PR returns 409.

## Verification

Run the workflow suite and the three additive fixtures:

```sh
dotnet run -c Release --project tests/Orchestrix.Workflows.Tests
dotnet run --file tools/OrchestrixHost/tests/T05BuildReviewChecks.cs
dotnet run --file tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs
dotnet run --file tools/OrchestrixHost/tests/T05DraftPublisherChecks.cs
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

The publisher fixture uses synthetic HTTP responses and disposable Git
repositories. It covers concurrent requests, branch collisions, cancellation,
lost acknowledgement and reconciliation of a closed PR. Both migration
lineages were checked for journal uniqueness, persistence and runtime grants.

## Deployment validation

Select the destination repository, install a dedicated publisher credential,
and connect the trusted materializer to the deployment before exercising a
hosted draft publication. The default composition leaves the publisher disabled.

## T05 serialization compatibility repair (4 December 2026)

The bounded repair uses explicit source-generated JSON metadata for v1 review
seals/reports, the T04 policy binding, candidate metadata, GitHub publisher HTTP
messages and scheduling persistence. It retains existing bytes, SHA-256 formats,
strict persistence options and publication controls. No migration, dependency,
default or provider/platform requirement changed.

[Verification and current limitations](../verification/t05-serialization.md).

## Isolated Git and publication races

Git review and push use fresh disposable metadata, empty templates and read-only source
objects. Source repository configuration cannot choose destinations, helpers, hooks,
TLS or revision replacements. Only named loose/packed review refs are supported;
symbolic refs and commondir/reftable layouts fail closed. The engine owns the immutable
object source and its filesystem parents. [ADR 0031](../adr/0031-isolated-git-publication-metadata.md).

The create claim is followed by a fresh remote repository/base/candidate and authority
check. A 201 response must describe an open draft with the approved identity and SHAs.
GitHub offers no atomic compare-and-create over target and head revisions: checks narrow
races, and mismatched results are refused, but cannot undo an external effect. Restrict
concurrent privileged ref/repository changes when enabling hosted publication. No hosted
acceptance is claimed. Receipt status records the observed publication state, not a
permanent assertion that the external PR has never subsequently changed.

## Claim exists but no matching pull request is visible

Treat this state as unresolved, including a crash after claim persistence but before
POST or a stale post-claim fence. Never delete, expire or reset the claim, infer that no
effect happened, or issue another POST. Preserve the append-only intent and claim.
Quiesce that manifest. Inspect the stable repository ID, exact branch SHA and all-state
PR marker read-only with an appropriately scoped publisher identity. Retain sanitized
evidence. The V05 candidate adds a dedicated lookup. Use the engineer CLI
`candidate reconcile TASK RUN DIGEST`, the team portal’s **Check for existing draft**,
or POST an empty body to `.../candidate/publication/<digest>/reconcile`. The exact
original reviewer needs current publication scope, task authority and the original
membership revision. A durable create claim must already exist. A stored receipt
can be read while publication is stopped. A pending claim requires the configured
publisher lookup and enabled publication control. The lookup checks the trusted
repository, remote base, PR marker, head and base identities and may persist a verified
receipt. It can run after a local ref moves or execution prerequisites expire.
A missing PR leaves the claim unresolved. A conflicting remote identity or changed
base requires operator investigation. Keep the claim intact. Manual remote cleanup
or a new publication needs separate product authority.

[Current scoped acceptance](../verification/t05-acceptance.md) supersedes historical
unverified wording only for the named checks and revisions.

## V05 candidate hardening

Candidate reads verify that the artifact is an ordinary private file under the configured private directory and reject linked ancestors or changed permissions. Bounded reads use the length of the opened handle. Immutable-write replay compares only the exact expected length, including when two workers stage the same candidate. Review decoding verifies the bytes' bound digest and the ordered, allowed paths before presenting changes or using them in a local Git index. A private, workload-inaccessible storage tree and trusted parents are deployment prerequisites. Concurrent changes by another process with the engine's own file privileges remain outside that guarantee.

The optional Docker adapter requires an image-resident executable path, rejects path traversal and direct invocation from workspace or device/pseudo-filesystem locations, and rechecks authority before image inspection and before starting each check. Operator-selected interpreters and arguments still require review. The synthetic fixture observes authorized and denied launcher actions without a Docker socket. Actual image behavior, resource enforcement and crash cleanup require the gated daemon qualification. Delegated-agent containment remains unqualified. [Publication boundaries](../adr/0031-isolated-git-publication-metadata.md)

On the management publication route, the engine rechecks the original authenticated
user and publication scope as well as workspace and manifest authority while the
request is running. The final check before disclosing the result also sees current
issuer, key, principal and session validity. If trust changes after an acknowledged
effect or read, the engine can still persist the verified receipt for recovery.
