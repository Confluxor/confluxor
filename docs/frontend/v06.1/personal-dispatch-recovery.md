# Personal dispatches awaiting reconciliation

In User mode, open the assigned engineering run and select **Unresolved dispatches**. The view shows the job, dispatch, current version, reason and UTC opening time. Refresh after an operator resolves a receipt. Policy incidents have workspace-level attribution and require administrative authority.

An interactive user with `workspace:read` can read the same data through `GET /api/v1/workspaces/{workspace}/self/unresolved?task={task}&run={run}` or the authenticated workspace CLI command `observe run-unresolved TASK RUN`. The selected workspace, current membership, current task assignment and source revision must agree with the immutable run registration. No command in this view settles a receipt.

The query selects the parent and at most 64 candidate stages. A current governed job in reconciliation must have an independently projected security decision for the same workspace, task, run, requester, job and dispatch. Only recipient-compatible, nonprivileged evidence is eligible. The response gives the database observation time. A result with zero rows means that this query found no qualifying open dispatches. A run with more than 64 candidate stages yields HTTP 429 and withholds the entire result.

The Worker records the response digest and rechecks the complete case snapshot, identity, membership and run binding at delivery under the scheduler grant. If a case changes or the grant is withdrawn before delivery, the response is withheld. The portal removes previously displayed rows when refresh fails.

## Acceptance evidence

The independent Kestrel fixture accepts `--unresolved` in `tests/independent/personal-governance`. The companion `cases.mjs` exercises the production query over synthetic PostgreSQL relations, including a 10,000-job and 10,000-event index plan. The portal unit and browser inventories map the projection to `engineer.personal-unresolved`. Integrated `test_operator_terminal_receipt` compares the pre-settlement result through the browser, CLI and database, then checks that the case disappears after the separately authorized administrative settlement. This journey requires native Worker, browser and PostgreSQL evidence on the frozen candidate.
