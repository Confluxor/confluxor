# Outcome reporting mutation receipts

The outcome confirmation, structured annotation and redaction POSTs require current
write authority before mutating retained reporting evidence. The stock Worker
separately authorizes the originating user's receipt after the write completes.
The post-commit snapshot checks exact current declaration, token, active
membership, accessible task and the configured action. Confirmation and annotation
also verify task revision, retained registration and correction rights where
applicable. Confirmation requires the registered requester or current task owner.

PostgreSQL checks the active member and observed scheduler revision under the
scheduler lock. Before committing a new reporting event, it re-evaluates write authority against the locked scheduler rows using a fresh database clock. Retention and source authority that expire while SQL is pending rolls back the prepared row. Exact replays also check current authority. The receipt must match the workspace, operation, kind, task,
logical stream, revision, server timestamp, original actor and committed JSONB.
An intervening redaction prevents a signal receipt. The existing governance
journal records the recipient, operation, policy and scope digest and exact
outgoing body digest. The bounded HTTP handoff rechecks the current bearer,
running credential epoch, exact reporting declaration and validity before
advancing the response bytes. The database transaction holds the scheduler lock
through handoff. The journal retains unresolved intent when acknowledgement is
uncertain.

The success response retains its status and revision fields. Denied and conflicting
responses carry no reporting details. If a change may have committed before an
unconfirmed response, resend the original operation and inputs once the applicable
authority is current. Old redaction markers without actor provenance still
suppress reports. Those markers cannot establish eligibility for a replay
receipt. New markers carry the original actor internally. There are no schema,
provider, platform or deployment-default changes.

## Verification

- The additive managed fixture uses real loopback Kestrel and a deterministic
  store implementing the observation and response delivery contracts. Its 13
  checks include success and exact replay across all three mutations, a lost
  effect acknowledgement, a Worker clock behind the database retention cutoff, empty conflict, declaration and membership withdrawal,
  actorless historical markers and transport cutoff at response start with zero
  body bytes.
- PostgreSQL 17.5 in WebAssembly ran 14 cases per lineage against the exact
  committed-row predicate. The portable fixture applies the full reporting
  migration. The legacy fixture applies the retained table definition and
  equivalent fixture grants because the embedded engine fixes the database name.
  This verifies predicate behavior and JSONB interpretation.
- The additive native probe builds with the managed fixture. Its legacy and
  portable modes each need a separately initialized disposable loopback native
  PostgreSQL 17 database and its synthetic password on redirected input. Both
  lineages remain unrun in the managed session. The native probe runs the exact
  embedded migration chain and exercises the scheduler lock and durable journal.
  Physical epoch rotation and database acknowledgement failure qualification
  remain open.

From the repository root:

```sh
dotnet build tests/independent/reporting/mutation-receipts/ReportingMutationReceipts.csproj -m:1 --artifacts-path /tmp/orchestrix-report-receipts
dotnet /tmp/orchestrix-report-receipts/bin/ReportingMutationReceipts/debug/Orchestrix.Workflows.Tests.dll
node tests/independent/reporting/mutation-receipts/postgres-predicate.mjs /absolute/path/to/pglite/dist/index.js
```

The disposable driver checks the exact SQL journal entries independently for both migration lineages. It verifies the complete response digest, originating actor, recipient, workspace and both operation identities. Run it on the native host with the existing PostgreSQL fixture prerequisites.

```sh
python3 -I -B scripts/platform/v06-focused-suite.py tests/independent/reporting/mutation-receipts native_receipts.py
```
