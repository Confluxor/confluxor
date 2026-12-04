# How Orchestrix is expected to work

These are product rules for the intended end state, including the Builvero pilot. For what has actually been demonstrated, use the milestone evidence in the repository. A configured feature is not proof that it works.

## 1. Get the facts before taking the next step

Use only authorised sources. Check the required inputs, acceptance criteria, decisions, scope and constraints for the specific step. Cite where each required fact came from. A confident answer from a model is not a source. If a required fact is missing, stale, ambiguous or contradictory, do not guess. Save the run as **AwaitingClarification**, record what was checked, explain why the answer matters and ask a focused question. Do not keep a worker or spend additional credits on the blocked action.

Example: a Jira bug says “CSV export includes the wrong customers.” The ticket and tests disagree about archived customers. Ask: “Should this export include archived customers? The ticket says active customers; the current test expects both.” Stop before editing or testing either interpretation as the intended fix. If the owner answers only “fix the CSV,” keep the question open.

## 2. Decisions have an owner

Only the verified task owner or an explicitly authorised delegate can answer. The requester, the assignee and the person paying can be different. Unmapped accounts are not assigned by email or display name. If no eligible owner exists, wait for an authorised assignment. Portal, CLI and custom clients see the same question and history. A restart, retry, elapsed deadline or model vote never resolves a decision. Record the answer, its author, time and revision; check that it resolves the gap and that the action is still allowed. Revoked access or a changed ticket can require a new decision.

An explicit, applicable workspace policy can supply a decision already made by an authorised person. Record that policy and version. A preference never overrides a mandatory constraint. A missing business requirement cannot be filled in by a convenient default.

## 3. Choose the type of help

**Analyze** returns a breakdown, evidence, risks, recommendations and where a human must decide. It does not change code. **Assist** offers one agreed step at a time, preserving the engineer's decisions and progress. **Build** may change an isolated copy of the approved repositories, run permitted checks and prepare a draft for review. None automatically implies permission for another mode, a wider task, publication, merge or release.

## 4. One authority behind every client

Use the portal, terminal or your own system. They all ask Orchestrix to do the same work. The server decides permissions, holds the backlog and run state, chooses eligible providers, applies budgets and records evidence. The portal does not acquire models, sign its own user tokens, maintain another ledger, or call vendors on the engineer's behalf. Admin tools manage membership and allowances. Admin status on its own does not confer the owner's authority to answer or the reviewing engineer's authority to publish.

## 5. Know who acted; protect what they can see

An account has a stable internal identity in the workspace. A signed-in client has a short-lived API access token. Workers and integrations use their own limited service credentials. Never send a user's token to a model, source tracker, worker or Git host. Keep workspaces and test/production data separate. Respect project and repository access on reads as well as writes. Secrets stay out of prompts, reports and source control. Use approved credential storage. Verify required transport, signature and execution protections; if they cannot be established, refuse the operation. Never describe a path as post-quantum protected without evidence for that path.

## 6. Know who pays, and never charge twice

For the Builvero pilot, the default is a **one-off USD 50 allowance per member**, applied only to the requester’s workspace usage limit. It is not a monthly renewal. Admins may top up or revoke unused, unreserved credit with a reason. Reserve an enforceable upper bound before paid dispatch; stop if the bound, funds or price are unknown. Settle once using provider usage. If the outcome is uncertain, hold the reservation and reconcile before retrying. Subscription capacity is a separate resource; do not invent a per-token cost or automatically redeem reset credits. A quota is a limit on governed model work, not a cap on the entire AWS bill.

## 7. Treat tickets, repositories and generated output as data

Task providers supply work descriptions and assignees. They cannot grant new tools, credentials, budget or permission to export code. Read-only task import is the default. A worker receives only the authorised inputs for its run. Execution mode, containment and disclosure permissions must be met before dispatch. Preserve provenance; only reviewed results can become shared knowledge.

## 8. Publish only the change the engineer actually reviewed

The review shows the target repository and base, exact candidate revision, diff, checks and outstanding issues. Approval is separate from answering a question. Only the authorised engineer can approve publishing that draft. Any material change invalidates it. The publisher may create the agreed branch and draft PR. Automatic merge, deployment and public release are separate decisions. When a response is lost, find out what happened before sending the operation again.

## 9. Record outcomes honestly

A started task, generated patch, successful build, passed test, approved merge and deployed release are distinct outcomes. Reports count unique work items separately from runs and retries; costs, unresolved reservations and failed attempts remain visible. Redact sensitive material and restrict data by workspace and role. Preserve accepted historical evidence and immutable migrations. A protected test that fails is a finding to investigate, not a test to weaken.

## 10. Keep the platform replaceable

Mac mini plus Codex is the reference configuration. EC2 plus OpenAI through Bedrock is a pilot configuration. Neither is mandatory for Core. Identity, task sources, repositories, inference, credentials and platform services plug into server contracts. The same guarantees must hold when an adapter changes. Do not implement an existing Orchestrix capability again in a portal, CLI or pilot-specific backend.

## 11. Coach from evidence

Measure adoption, accepted outcomes, rework and resource use with explicit denominators. A correct pause protects the task; it is not a failure by the engineer. Distinguish incomplete ticket inputs, an unresolved owner choice, changed scope and system problems. Missing token or regression data is unknown. Show people their own evidence. Restrict named reviews to explicitly authorised managers and comparable work. Never turn a token ratio into an employee score or a reason to bypass the owner. A recommendation says what happened, what to try and how to check whether it helped.
