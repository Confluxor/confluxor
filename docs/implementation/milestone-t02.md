# T02 work sources and backlog

Status · Draft source and offline fixtures. Build, execution and independent
review are pending. T01 was integrated at `4e4c779e1a41f794533cd9aa4f9831fd5ba196c4`
within its recorded scope. The acceptance handoff supersedes the older draft
status. Live tenant sign-in, live source sync and production acceptance remain open.

T01 supplies verified canonical principals, live membership status and workspace
roles. CORE supplies the owner and delegate check at clarification and dispatch.
B supplies the atomic scheduling store. T02 adds source-specific adapters in
the management worker and a canonical backlog in that existing store.

## Import and access

A task retains its allocated internal ID across deliveries. Its source identity
is workspace, connection, immutable project or repository ID, and immutable
issue ID. Each observed change includes source provenance, display key, source
URL, created and updated times, content revision, status, title, description
when supplied and original assignee IDs. An omitted inventory item is marked
inaccessible because absence cannot establish deletion. An adapter can report
an explicit deletion. A provider denial or malformed page invalidates the
affected container. Partial inventories and expired snapshots cannot supply
actionable task content.

Sync processes one page per call. Follow the response's `more` flag to finish
the cycle. A cursor or completed watermark advances in the same transaction as
the page. A durable retry deadline preserves that cursor. The first inventory
and post-expiry refresh read the entire permitted container. While inventory
evidence is fresh, overlapping incremental fetches use an updated-time watermark.
Incremental results cannot renew inventory freshness or infer deletion from
absence. Explicit reconciliation can start a full inventory early when no page
is pending.

A workspace administrator verifies the external account ID out of band before
attesting a binding to a T01 principal. The target must have an active membership
and an explicit container reader grant. Jira and GitHub display names and email
addresses never enter identity resolution. An administrator can explicitly
assign unresolved tasks and delegate access to another granted member. A local
assignment that conflicts with current source ownership blocks owner-dependent
work until the administrator aligns or clears it. An active administrator sees
workspace backlog states. Engineers see available tasks only as their verified
owner, explicit assignee or delegate. Audit history captures actor, time, links,
assignments and source assignee revisions.

Trusted run composition can obtain the current scope through
`SchedulingTransaction.ResolveBacklogAuthority`. The existing scheduler
rechecks it at admission, clarification, lease acquisition and effect
invocation. A stale run stays blocked. T04 owns the run-facing replacement
workflow and refreshing the required evidence for a revised task. No attachment
is fetched or issued as an execution capability. Description text is source
data, including Jira's document representation. Ticket links and text supply no
repository authorization, disclosure permission, spending authority or review.

## Integration checks

- Run `dotnet run --project tests/Orchestrix.WorkSources.Tests` with the approved
  offline toolchain. Its fixtures cover T02-1 through T02-4, including both
  provider page formats, restart around the commit boundary and a direct API
  fixture without portal routes.
- Review exact protected migration expectations for legacy 6 and portable 1006.
  Verify fresh and upgraded test databases, runtime grants, restart persistence
  and concurrent sync on PostgreSQL 17. Existing protected expectations and
  published evidence stay in their recorded scope.
- Check pagination under concurrent source changes and provider indexing lag,
  credential expiry and workspace revocation during sync. Pagination cursors and
  freshness bounds govern observed source state. Live pilot checks must
  establish the tenant scopes and expected revocation lag before activation.
- Confirm operating and retention limits for the per-container payload and
  audit history on the intended pilot workload. Review independent provider
  enablement and test the affected deployment matrix.

[Configuration](../configuration.md#work-sources-t02-draft) ·
[Architecture decision](../adr/0027-canonical-backlog.md) ·
[Original default profile](../deployment/default-profile.md)

Provider contracts used by the draft are Jira Cloud enhanced search and
GitHub REST repository issue listing. Jira delta queries use the documented
epoch-millisecond form of the updated field. The GitHub adapter keeps
pagination on the configured host and skips pull request records.
[Jira enhanced search](https://developer.atlassian.com/cloud/jira/platform/rest/v3/api-group-issue-search/) ·
[Jira updated field](https://support.atlassian.com/jira-software-cloud/docs/jql-fields/#Updated) ·
[GitHub repository issues](https://docs.github.com/en/rest/issues/issues#list-repository-issues)

## V03 follow-up

The source checkpoint now preserves conflicts between equal-time source revisions and denies access until a newer source observation resolves them. An equal-time visible replay leaves an explicit deletion in force. Work-source credential references bind to one workspace connection and upstream tenant. The [V03 T02 verification ledger](../verification/v03-work-sources.md) records the added fixtures, native integration gate and external acceptance dependencies.
