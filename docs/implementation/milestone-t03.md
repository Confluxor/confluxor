# T03 member allowances and activity

Draft on accepted T02 baseline `062d7bd44a12adb017e5ee47c30730181eef9c4a`.
Source and fixtures are unverified. No builds, tests, migrations, live inference
or spending took place during this pass.

T03 uses B's atomic scheduling transaction, capacity accounts, reservations
and settlement evidence. T01 supplies current scope and membership. T02
supplies stable task identity and independent owner/requester authority.
I's durable execution evidence supplies confirmed outcomes. The process-local
telemetry journal is insufficient for restart-stable member reports.

The first pilot enrolment activates allowance enforcement for governed jobs
in that workspace. A scoped administrator may explicitly enrol an active
member once under the pilot programme. The initial grant defaults to USD 50
and can be overridden at enrolment. Administrators can top up or revoke
unreserved allowance and set or clear a cumulative ceiling. Existing holds
and settled amounts survive a ceiling reduction. All changes carry an
operation ID, actor and reason. Keep reasons free of sensitive data.

Clients use the same workspace API. Submit a credit command to
`POST /api/v1/workspaces/{workspace}/members/{principal}/credit` with
`operation`, `change`, `usd` and `reason`. The change values are
0 enrol, 1 top up, 2 revoke and 3 set ceiling. Omit USD to use the pilot
default or clear a ceiling. Use `GET .../activity/self` with
`workspace:read`, or `GET .../activity` and
`GET .../members/{principal}/activity` with `workspace:admin`.
The server also verifies current workspace membership and role.

Supply `fromUtc` and `toUtc` in UTC. Counters use a half-open enqueue cohort
and currently known outcomes. Balance is a current ledger snapshot. Rates are
fractions with their denominators represented in the response. Mean time to
outcome is in seconds from enqueue to recorded completion. Attempts require
invocation evidence. Dispatch intents and unknown attempts are counted
separately. Retries count subsequent confirmed attempts for the same task and
mode within the queried scope, including earlier history when establishing
whether an attempt is a retry. A provider success supplies produced-work
evidence and a coordinator success supplies completion evidence. Publication
count is unknown pending durable publication evidence.

Trusted scheduler composition supplies a versioned UTC quote for the exact
work. A subscription may consume a configured flat amount per confirmed
invocation. Provider cost remains separate. Paid reservation uses a single
USD bound and exact matching B provider-cost resource. Paid actuals use
existing provider usage evidence. The allowance debit rounds up to six USD
decimal places. Known actuals settle once. Unknown usage holds its reserved
allowance through restart. Reports count provider cost once per attempt and
cover governed inference only.

## Integration gates

- Review and apply the two additive migration variants in an isolated test
  deployment, then verify the runtime's append-only privileges and competing
  reservations through independent database sessions. Protected T01 and B
  fixtures pin the previous migration tail/count and require integration review.
- Connect the trusted quote producer and member-authenticated CLI and API
  submission to the shared scheduler. The management API exposes allowance
  and report operations. The current standalone operator entry point retains
  its existing profile.
- Establish provider-side enforcement and a fresh authoritative price source
  before any positive paid invocation. The existing coordinator denial still
  applies. Review subscription quota-debit policy before live use.
- Verify outcome and clarification metrics with durable I history, and connect
  publication counts when a durable publication signal exists.
- Check native macOS and portable deployments during acceptance. Source review
  found no new concrete provider or OS dependency. The opt-in workspace
  programme and administrator-configurable grant preserve the subscription-first
  default. Independence checks are pending.

The legacy and client credit routes recheck the requesting authority after staging the allowance event, balance change and success audit. The scheduler writer protects current administrator and target membership. Exact credit retries preserve the operation ID, command and original acknowledgement shape. [Commit authority evidence](../verification/v06-workspace-mutation-commit.md)
