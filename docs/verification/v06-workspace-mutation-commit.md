# Workspace membership and allowance commit authority

The Worker checks the request bearer, endpoint permission, verified transport and
running credential epoch while selecting a membership or allowance change. The
PostgreSQL scheduler rechecks the same request after staging the domain rows,
scheduler revision and successful audit entry, immediately before issuing the
commit. Invitations also recheck the target's verified user link. A failed final
check rolls back the complete transaction and returns an empty 404. An adapter
eligible for managed workspaces must provide the commit check. The direct
in-process fixture contract still evaluates its request callback inside its
atomic transition.

The existing scheduler writer lock protects the acting administrator's workspace
role, the target's current workspace state, expected revision and the last-admin
guard. Credit requires an active target in the workspace. An administrator can
disable a previously linked member after that identity link is withdrawn. Commit
and rejection use the existing typed governance evidence. No schema, provider,
platform or default funding changes are required.

The membership routes and the legacy credit route keep their empty success
responses. The client credit route keeps its version and before/after balance
receipt. Exact credit retries remain available to the same current manager and
retain the existing replay shape. The commit check protects staged changes.
If the database response is uncertain, retry the same credit operation; for
membership, read the current revision before attempting the action again.

```mermaid
flowchart LR
    Request[Current request authority] --> Writer[Scheduler writer verifies current role and target]
    Writer --> Stage[Stage domain changes, revision and audit]
    Stage --> Recheck[Recheck request authority]
    Recheck -->|Current| Commit[Commit]
    Recheck -->|Withdrawn| Rollback[Roll back and return an empty 404]
```

## Verification

The additive Kestrel fixture covers post-staging bearer, transport and invitation
target withdrawal, current authorized actions and exact receipts, replay,
conflicts, preserved disable behaviour and missing managed commit capability.
The new native fixture is compiled. Its two modes apply the complete legacy or
portable migration chain to an isolated loopback test database. They use a second
database session to prove the scheduler writer lock is held when trust changes
and inspect the eventual domain revision and success audit. The native workloads
and installed credential rotation are pending.

```sh
dotnet build tests/independent/governance/workspace-mutation-commit/WorkspaceMutationCommit.csproj -m:1 --artifacts-path /tmp/orchestrix-workspace-commit -p:NuGetAudit=false
dotnet /tmp/orchestrix-workspace-commit/bin/WorkspaceMutationCommit/debug/Orchestrix.Workflows.Tests.dll
```

For either native mode, append `native legacy PORT` or `native portable PORT`
and supply the matching disposable PostgreSQL test password on redirected input.
