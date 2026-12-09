# Qualified routing and durable scheduling

The worker loads the operator's qualified route inventory and exact run grants. Each choice carries its own recipient, model, funding, evidence digest and price or entitlement. Explicit role grants narrow the choices for that stage. If policy compares several alternatives, it filters by grant scope, validity, declared input/output requirements and the lower bound on required repository and ticket bytes. It evaluates each remaining candidate's exact authorization with `EvidenceRouter` and compares the same union of reviewed fixtures. Incomplete coverage produces no score. The dispatch path checks the final serialized context and current authority again.

| Configuration | Meaning |
|---|---|
| `gateways.routing.version` | Operator identity for a ranking policy. Required if one role has multiple alternatives. |
| `priority` | `Weighted` uses quality, normalized latency and token efficiency. `Quality` orders by reviewed pass rate. `Latency` orders by average reviewed latency. `MaximumCost` prefers the lower verified maximum USD exposure. `Privacy` prefers in-deployment processing. `Local` prefers local funding inside the deployment. `Provider` prefers the exact `preferredProvider` registration. |
| `subscriptionFirst` | Explicit preference among eligible comparable routes. Does not authorize paid alternatives. |
| `qualityWeight`, `latencyWeight`, `tokenWeight` | Nonnegative weights, at least one positive. Ties use deterministic provider/model ordering. Each exact run/role grant can select its own eligible provider set. |
| `minimumInputTokens`, `minimumOutputTokens` | Per-role minima on the run grant. The full serialized prompt must also fit the selected route's separate input and reserved output budgets. |
| `gateways.capacity` | Map registration ID to exact `model`, positive `routeLimit` and optional `sharedRuntime`, `sharedLimit`, `workspaceLimit`, `memberLimit` and `startsPerMinute`. Pending leases reserve a start, and a dispatched request counts through the minute even after terminal settlement. The local route limit cannot exceed signed maximum concurrency. Two registrations may share one runtime/account pool. |
| `ORCHESTRIX_MANAGEMENT_ENGINEERING_WORKERS` | 1–32 polling workers sharing the existing scheduler. Default 1. Independent author stages can run concurrently within a Build. |
| `fallbackFrom`, `allowPaidFallback` | An explicitly granted replacement run may refer to a cancelled/rejected, effect-free predecessor on another provider. Paid fallback needs a separate grant flag. Scope, revision, principal, mode and absence of children, settlements and active reservations are checked transactionally. Only one successor may be admitted. |

For example, a local runtime with two qualified models can register each route at its actual model limit and configure the same pool name and `sharedLimit: 1` for both. A separately funded remote route can have a larger capacity. Workspace and member limits count held concurrency reservations in the existing acquisition transaction. A cancelled connection leaves an uncertain slot occupied until terminal confirmation. A live account's capacity and billing require independent qualification.

The management graph returns ranked route evidence for an explicitly compared choice and per-stage resource holds and settlements. Static catalog choices do not require a benchmark or model call at startup. A revision mismatch or newly unavailable prerequisite denies the old stage. An ambiguous external effect requires reconciliation before any paid replacement. Provider telemetry and benchmarking feedback remain limited to independently reviewed, dated inputs.

## Local checks

The registered Workflows executable checks eight stock routing cases covering all seven priority modes plus a required output that no route can satisfy. Five scheduler journeys contend across provider, shared pool, workspace, member and rolling-minute scopes and check reservation retention after cancellation and release after terminal reconciliation. The fallback fixture submits real plans, rejects missing paid permission, rejects an active predecessor and admits one successor to an effect-free cancelled run. The original ten Routing scenarios and Milestone B queue/accounting tests retain their own counts. [Runtime regression](v03-runtime-acceptance.md)

The first routing test exposed omitted JSON settings deserializing to zero weights and ages. Deployment settings now have explicit constructor defaults. A first fallback test submitted Build without the fixture's required candidate store and incorrectly expected a completed enqueue status while a question was open. The corrected Analyze fixture checks the durable clarification state for both admitted runs. No change was made to financial or clarification requirements.

## Reviewed implementation outcomes — R-RUN-053

The qualified stock catalog can use an operator-selected cohort of locally approved serial Build outcomes to select the author. Each fixture names one source backlog task, its current revision and one exact draft approval digest per provider. All fixtures cover the same routes and there are at most 32 task–provider pairs. Configure the cohort on the trusted deployment, after the source runs complete. For example, a one-fixture policy for a small controlled evaluation can use the following fragment, substituting deployment-issued task, revision, route and approval values.

```json
{
  "routing": { "version": "approved-author-v1", "priority": "Latency", "minimumReviewedFixtures": 1 },
  "reviewedAuthorFixtures": [
    {
      "sourceTask": "<source-task-uuid>",
      "sourceRevision": "<current-source-task-revision>",
      "approvals": {
        "<registered-route-a>": "<first-approved-manifest-sha256>",
        "<registered-route-b>": "<second-approved-manifest-sha256>"
      }
    }
  ]
}
```

The qualification signer must bind a stable `modelRevision` to each route. The dispatched receipt identifies its provider, model, declared revision, recipient, protocol, certificate, endpoint and independent assessment through a version digest. Refreshing a quota or status timestamp preserves comparable identity. Changing the model revision under the same alias invalidates prior observations. A provider's unknown or unverifiable revision is ineligible for this policy.

The worker checks the reader's access to each source task and verifies its reviewer's current authorization, source revision, repository and target, exact sealed approval, content-addressed accepted candidate, mandatory deterministic checks and separately settled author and reviewer dispatches. For each source task, comparable authors received the same required data, instructions, verification policy and selected evidence. The comparison uses actual persisted coordinator elapsed time and input plus output tokens. Output usage must agree with the terminal stage settlement. Neither a reservation nor an estimated runtime supplies a measurement. The evidence router retains its independent eligibility and funding gates and records the approval seals in the author-stage decision. Missing, stale, drifted or incomparable observations block the opted-in selection. All source executions, settlements and approvals must be at most 30 days old.

These samples measure costs in tokens and latency for **approved first-pass implementation outcomes**. Selection from approved candidates cannot estimate the overall pass rate of a provider. A failed candidate, revised initial proposal, parallel author contribution or unversioned dispatch cannot enter this cohort. Other stages continue to use independently qualified comparison inputs. Representative performance, live model revision stability and live funding still need external verification.

The registered Workflows executable (`dotnet run --project tests/Orchestrix.Workflows.Tests --no-restore -p:BuildInParallel=false`) exited 0. It used three synthetic qualified providers, real Git candidates, independent review dispatches, durable-store contracts, coordinator measurements and exact local approval. The selected author matched the shortest measured duration and every assessment referenced the corresponding approval. Missing or stale approvals, a changed source revision and a changed signed model revision each denied selection. The installed-worker gate also approves a local-only profile candidate through the API, restarts on the cohort configuration, submits another Build, and checks the CLI and API graph for its exact approval and positive elapsed time. That installed check requires disposable PostgreSQL. [Runtime verification](v03-runtime-acceptance.md)

## Workspace funding allowances

New member-bound monetary jobs reserve their maximum separately against the global balance, provider balance, workspace balance and the requester's allowance, in one scheduler transaction before dispatch. The workspace comes from the registered membership and task checkpoint. Project IDs and incoming provider data cannot select an account. Metered and prepaid allowances are separate by funding and currency. A workspace can authorize both. Subscription usage and local compute continue to use their own resource types. The shipped financial recipient profiles use USD.

The management worker accepts an authenticated, empty-body request of the following form. Substitute the workspace and a fresh UUID for the placeholders. The caller needs a user identity with `workspace:admin` and current administrator membership in the named workspace.

```http
PUT /api/v1/workspaces/{workspace}/funding-allowances/{operation}?funding=MeteredMonetary&limitUsd=10&openingConsumedUsd=0
```

Use `PrepaidMonetaryCredit` for a prepaid allowance. Specify the total ceiling and already consumed opening amount in USD with up to six decimal places. An identical operation from a current workspace administrator returns 204 on replay. The scheduler serializes membership with an allocation and rechecks the invoking identity immediately before PostgreSQL commits. A withdrawn identity rolls back pending effects and records a separate denial. Conflicting terms, a second allocation for the same workspace and funding source, or a pending legacy liability prevent provisioning. Opening consumption must cover previously settled attributable spend for the same currency and funding. The allowance is an immutable cumulative ceiling. No automatic rollover or reset occurs. Existing member credit adjustments remain available through their existing API. The installed gateway's global/provider accounts, independently qualified effect bound and exact spending grant remain additional prerequisites.

Older persisted checkpoints retain their original admission semantics. A subsequently configured workspace account applies when they next acquire a lease. Pre-existing dispatched effects retain the original reservations and reconcile normally. Missing usage retains the full workspace and member holds across restarts until attributable settlement. The graph identifies the workspace reservation as `Workspace`. The scopes show independent limits on one charge and should never be added together to calculate cost.

| Verification | Evidence |
| --- | --- |
| Metered and prepaid contention | `tests/Orchestrix.Workflows.Tests/WorkspaceFundingChecks.cs` runs two parallel acquisitions across distinct providers and members, confirms one winner, allows a second workspace, preserves unknown exposure after cancellation/restart, settles a replay once and verifies the opening balance from historical spend. Both nested journeys passed. |
| Independent limits and reporting | The Workflows qualified-gateway, native managed-financial and parallel-author fixtures assert all global/provider/workspace monetary rows. `Orchestrix.MemberCredits.Tests` verifies unchanged requester balances and one reported provider charge. |
| Administrator boundary | The T06 HTTP server fixture exercises current-workspace admin, ordinary user, other-workspace admin, identical replay, conflicting replay and duplicate query fields. The installed runtime fixture provisions via authenticated HTTP and joins the workspace receipt to a real workflow stage. PostgreSQL installation evidence remains subject to the native verification gate. |

### Reading financial evidence on the stage graph

`plannedFunding` identifies the role grant where one exists. `funding` identifies the scheduled job's funding class. Pending, conditional and unused roles without a job report `Unknown` for job funding. A planned maximum can still be present. The `resources` collection always consists of actual reservation rows. A USD 10 workspace ceiling can authorize several USD 1 child reservations. A child settling a USD 0.25 charge retains the original USD 1 maximum and releases its outstanding hold. A completed metered-only author/reviewer workflow in this fixture therefore accounts for USD 0.50 in total. The mixed workflow accounts for USD 0.25. There is no inference charge for the local verification stage or unused revisions. Workspace allowances are immutable under this policy. Independent member revocation and operational dispatch controls retain their existing behavior. [Corrective receipt](../verification/v03-runtime-acceptance.md#workspace-funding-graph-correction)
