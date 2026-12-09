# Delegated workspace provider eligibility

A deployment operator can grant an active workspace administrator permission to restrict provider eligibility for one workspace. The Worker uses the running provider registry and verified engineering catalog and stop controls as the installation envelope. The policy applies to provider identifiers across both ordinary and fallback work. Existing routing, model qualification, credential, disclosure, stop and financial rules continue to apply.

## Grant and commands

Add this entry to the existing installation grant declaration and activate its exact digest using the [installation grant procedure](integrated-management.md#installation-reads). The example uses synthetic identifiers. Omit `expiresAtUtc` for a grant that lasts until withdrawal.

```json
{
  "principal": "22222222-2222-4222-8222-222222222222",
  "operation": "installation.workspace-providers.manage",
  "workspace": "33333333-3333-4333-8333-333333333333",
  "expiresAtUtc": "2027-01-31T15:00:00Z"
}
```

The authenticated human also needs the token scopes `platform:workspace-providers:manage`, `workspace:read` and `workspace:admin`, plus current active administrator membership in the exact workspace. Grant expiry and withdrawal remove authority to inspect or edit the restriction. Previously committed restrictions remain effective.

Select a workspace in the CLI and use `workspace providers` to read its revision and current installation digest. Run `workspace restrict-providers OPERATION EXPECTED_REVISION INSTALLATION_SHA256 [PROVIDER...]` to replace the allowlist. Omit all provider arguments to deny every provider in the workspace.

| Method | Path | Contract |
| --- | --- | --- |
| GET | `/api/v1/configuration/workspaces/{workspace}/providers/eligibility` | Version 1 reports the workspace UUID, revision, current `installationRevision`, prior `operation`, selected `allowedProviderRefs`, installed `eligibleProviderRefs`, and intersected `effectiveProviderRefs`. Revision 0 returns null for the previous operation and allowlist and inherits installation eligibility. |
| POST | Same path | Send `{ version: 1, operation, expectedRevision, expectedInstallationRevision, allowedProviderRefs }` with a unique operation UUID and an allowlist of up to 64 distinct provider IDs. The response binds the operation, workspace, committed revision, original installation digest and canonical allowlist. |

A stale workspace or installation revision returns 409. Reuse of the same operation by the same actor with the same expected revisions and equivalent provider set returns the original receipt, including after a later revision. Reusing the UUID for different inputs or for another actor returns 409. An uninstalled or currently disabled provider returns 422. Current scope or role refusals return 401 or 404. Unavailable policy storage, grants or verified running configuration returns 503. Read again after a conflict or a declaration change before submitting a new operation. For rollback, submit the earlier provider set against the current revision and installation digest. Explicit lists continue to restrict providers after a restart, even if the installation later adds a provider.

## Runtime and storage

```mermaid
flowchart LR
  Grant[Current exact-workspace installation grant and token scopes]
  Admin[Current workspace administrator]
  Install[Verified registry, catalog and stop controls]
  Operation[Versioned policy command and audit]
  Policy[Latest workspace provider allowlist]
  Grant --> Operation
  Admin --> Operation
  Install --> Operation
  Operation --> Policy
  Install --> Scheduler[Existing qualification, routing and reservation]
  Policy --> Scheduler
  Scheduler --> Intent[Durable dispatch intent]
  Intent --> Dispatch[Bounded scheduler lease at provider handoff]
  Policy --> Dispatch
  Dispatch --> Adapter[Begin credential or transport operation]
  Adapter --> Pending[Release lease before waiting for provider]
```

Migration 29 or portable migration 1029 adds an append-only policy history. PostgreSQL serializes membership changes, provider restriction updates, admission and dispatch using the existing scheduler lock. After durable dispatch intent is acknowledged, a short transaction takes the scheduler authority lock and checks the exact lease, current workspace policy, membership, source, required inputs and reservation against the database clock. A committed restriction or withdrawal therefore precedes and denies later credential, adapter or transport handoffs. Separate gateway and native adapter stages each obtain current authority before starting a new credential or inference operation. In-flight work is cancelled when the watcher observes withdrawal. Unknown usage remains reserved for qualified reconciliation. The bounded management response rechecks the administrator and the exact persisted revision or receipt at handoff. The policy wire surface exposes provider identifiers and revisions.

Model-revision restrictions, delegated governance rules and management of routing limits or workspace ceilings remain separate contracts. Portal integration and native PostgreSQL/Worker qualification remain open in this work item. The provider policy introduces no provider adapter or platform dependency and leaves the default subscription-first workflow intact for workspaces without a policy.

## Focused verification

- `dotnet run --project tests/independent/provider-dispatch-handoff` covers serialized synthetic acquisition, invocation, transport handoff and in-flight withdrawal.
- `TMPDIR=/private/tmp dotnet run --project tests/independent/workspace-provider-policy` runs the in-memory scheduler and synthetic Kestrel/CLI checks on macOS. A canonical private temp path satisfies the existing descriptor-based grant custody check.
- `node tests/independent/workspace-provider-policy/migrations.mjs /absolute/path/to/pglite/dist/index.js` exercises both complete migration lineages, current projection, append-only privileges, portable schema verification and physical snapshot restore in PostgreSQL 17 WASM.
- The same .NET fixture supports `native portable PORT` or `native legacy PORT` with a synthetic loopback test-database password on stdin. It checks native CAS contention, replay, membership withdrawal, late actor withdrawal and reopened data. These paths await native qualification.
