# Milestone I · Integrated observability candidate

**Private draft.** [Receipt](../verification/milestone-i.md) ·
[Instrument and measurement ADR](../adr/0024-observability-instruments.md)

## Management integration

Set both management telemetry settings to enable the candidate in G's explicit
`manage` mode. The dashboard adds a task telemetry action. The corresponding
`GET /api/v1/tasks/{uuid}/telemetry` uses the existing read-or-submit bearer
grant and exact task UUID. The service instance is G's authorization boundary.
The view combines current G status with retained observations for that task
within that instance. Missing authentication yields 401 and an unknown task
yields 404. `GET /api/v1/telemetry/operations` uses the same instance grant
for readiness, cumulative process CPU ticks, working set bytes and rejected
events. Unsupported process values remain null. Supplying no telemetry settings
leaves both routes absent.

G samples queued/completed status after successful, authenticated task GET and
PUT operations. Times are observation times. A polling client may miss the
queued state. The queue's durable snapshot contains only current state.
Task histories and the scope ID are process-local, so a restart can provide
current status and new observations after polling resumes. Pruning occurs on
journal use and G's queue pump ticks. At capacity, the journal keeps existing
entries until expiry and counts rejected new entries for trusted composition.
This counter includes retries of rejected events and appears only in the instance-wide operations view.

## Evidence projection

The Core library accepts only identifiers, typed codes, timestamps and numbers.
Trusted application composition must authenticate the source, authorize its
scope and assign stable opaque task and catalogue aliases. Provider and model
aliases and a separate optional reported model-version alias are distinct.
Never derive the reported version from F's review or snapshot versions. Do not
encode credentials, raw IDs from provider accounts, or payload text as aliases.
Bind each event's job, execution, attempt and scope to authoritative source
records before recording. The in-process read grant is an exact task key
supplied by trusted composition after authentication. It is a filter inside the
trusted host. Callers must keep direct journal access away from untrusted code.

| Source | Candidate output |
| --- | --- |
| B scheduling and durable execution | Job claim count, linked stage/outcome pairs by sequence, queue wait, coordination duration and independent provider/coordinator outcomes. |
| B capacity and reservations | Limit, consumed and reserved amounts with explicit units, periods, currency/window aliases, estimates and revisioned actuals. Select one authoritative ledger account per resource before summing across constraints. |
| A/B typed quota | Usage percentages and window durations per numeric bucket/window slot. Snapshot percentages never become attributed charges. |
| F reviewed fixtures and trusted quality decisions | Counts by provider/model/version/task class and evaluation cohort. A later decision revision can reverse an earlier decision. |
| G management | Sampled task status history and a scoped JSON view. |

Pass execution stages in durable sequence order. The projection uses slots
`2 * sequence` and `2 * sequence + 1` for stage and stage outcome. Accounting
slots represent an immutable logical resource binding. Advance its revision
with source observation time for a correction. Exact retained replay is
idempotent. Conflicting same-version data and incompatible revisions are
rejected. Accounting summaries use the highest retained revision, count
unknown amounts, and report a reconciliation difference only over paired
reserved and actual values at the same revision. Recording is per event. Check
each write outcome and treat a partially ingested projection as incomplete.
Accumulate coverage separately for attempts with
no observation. Duration summaries expose nearest-rank p50/p95 and sample count.

For drift, isolate each comparison run and time window in a trusted slice.
Pin one fixture set, dataset, gate, review policy and exact model cohort.
Pair each reviewed sample with the baseline decision for the same fixture.
Keep earlier baselines and
comparisons in the operator's approved evidence store. Missing samples below
the minimum produce insufficient data. Investigate fixture mix, review-policy
change, model-version binding and missing evidence before escalating a
regression. Use existing authorisation for any rollback or routing change.
Alert rules use the latest eligible sample in a fixed window. Persist the
previous scoped state in a future sink to deduplicate openings and recoveries
across restarts. Missing data keeps an active alert open.

The B/F adapters consume supplied evidence. Live storage readers, a management
work catalogue, an authoritative alias registry, cross-task cost per accepted
task, human intervention evidence, periodic operational sampling, durable
telemetry, an outbound export sink and alert delivery/acknowledgement remain
open. G has a separate queue-check source and cannot infer real-work execution
or quality from it. JSON is served only for authorized local reads and contains
the same allowlisted event DTO stored in memory. Raw logs, headers, prompts,
repository paths, grant metadata and provider payloads have no fields in it.

[T03](milestone-t03.md) drafts member allowances and scoped reports using this
boundary. See its integration gates for verification and live acceptance.
