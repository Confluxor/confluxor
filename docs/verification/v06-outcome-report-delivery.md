# Outcome report delivery

The six report reads (self, self financial, named member, task, aggregate and export) select a recipient, workspace, report type and optional subject/week before reading the report. The stock Worker requires the existing durable scheduler and reporting store. The scheduler revision selected before the projection must still be current under the writer lock when sending the sealed response. Membership, assignment and backlog source changes already advance that revision. Successful reporting signal insertion, redaction and actual retention deletion now advance it in the same transaction. A read's access-audit row and creation of its immutable aggregate release do not change source inputs. Before inserting the first release, the stock reporting store must still hold its selected scheduler revision, current recipient authority and unexpired retention window under the writer lock. Concurrent source changes cannot freeze a stale derived aggregate. Execution-ledger facts remain bounded as-of observations; execution start and finish use their own transaction boundaries. Changed source evidence returns conflict and requires another read. Unknown financial values and aggregate identifier suppression remain part of the original response contract.

The current token, running transport epoch and exact loaded reporting declaration are checked when releasing bytes. Each body is subject to the existing bounded Kestrel write and a conservative expiry derived from the selected workspace's live source and retention deadlines. The existing response decision journal binds the actor, recipient, selected scope and payload digest. Lost completion leaves the durable pre-write record unresolved.

| Check | Evidence |
| --- | --- |
| Member access record and aggregate release, including precommit withdrawal and conflicts | Eight deterministic service cases in `tests/independent/governance/reporting-read-authority` |
| Read response, selected scope, changed source, exact body, aggregate suppression, identity withdrawal at Kestrel start | Fourteen managed selection, transaction and HTTP cases in the same project with `--handoff` |
| Original reporting contracts | Existing reporting server and aggregate suites |
| Actual scheduler/redaction/prune ordering and independent durable evidence | Two lineage workloads in `test_native.py`; native qualification pending |

This entry covers report reads. Separate mutation-receipt delivery, external reporting adapters, controlled resource measurements and the integrated cumulative run retain their own gates.
