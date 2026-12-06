# V04.1 idle correction candidate

## Disposition

The original candidate was `55a2d242138adc26ef5de572a070e4a9e8cd2913`. V3 rejected the OFF-first median of 0.020831277060661457 incremental worker CPU cores against the 0.02 limit. Its ON-first median was 0.016666726558577878 and the 42 non-idle evaluations passed. The V3 decision SHA-256 is `86a705840ed497219c748e8555df8b66816acb2ea2ab0d4bbdc9cfa51d2fce1c`. Its consumed authorizations and decision continue to apply to that revision. The later diagnostic completed four idle arms and twelve windows with exit 0 and unchanged IPC allocations. The successful reference runner is `diagnostics/v041-idle-plan.4h4y4JUs/native_idle_locale_fixed.py` in the operator workspace.

In each telemetry-enabled baseline arm, 1,160 recovery spans filled the 512-slot history and evicted 648 spans without a workflow. History reached about 373 KB. In matched 65-second instrumented settled windows, OFF/ON recorded 1,041/1,210 verified checkouts and 7,287/8,470 relation statements. These are baseline observations. Corrected worker and database CPU, observer overhead and the below-0.01-core engineering objective in both orders await the separate native comparison. Formal acceptance retains its 0.02 budget and needs fresh authority. V05 remains at `101c96b2a5b9cc053af9be14b75cc6f37a0bcc24`.

## Recovery and trace retention

Correction A is `8f17ac39578e2d5eb28a378ae2e2ea0e8709832a`. An automatic engineering worker probes for expired work once. A successful negative returns immediately. A positive hint or an adapter without a hint enters the existing recovery operation. Failed and cancelled probes produce a correlated span and propagate the original failure. Recording a monotonic start before discovery lets the listener preserve elapsed probe time even when the Activity is created afterwards. Explicit recovery retains its encompassing span. Scheduling, reservation, evidence and authorization writes still use the same fenced transactions.

The standalone Release test exercises two concurrent workers, a positive racing to zero, legacy fallback, real expiry and stale lease denial, exceptions, cancellation, elapsed time, shutdown and explicit correlation. Across 1,200 empty polls, history containing one useful span and history containing 512 useful spans retained their original contents, with no evictions. Nine cases passed, zero failed or skipped, exit 0. The empty-history regression failed against the original code, and the elapsed-time regression failed against the first implementation.

## Portable runtime checkout

Correction B is `e828a69b434de3725d5504f45d8acb6ec6bb93b2`. PostgreSQL evaluates seven separate boolean output expressions in one SELECT. Each uses the same schema-qualified text and the same `to_regclass(...) IS NOT NULL` predicate, with positional text parameters. One row holds the complete vector. The reader requires the seven columns, consumes exactly one row and rejects a second result. A null or invalid value, cancellation or interrupted read prevents the connection from being returned. The existing catch disposes the connection on failure.

| Qualified name | Schema verifier inputs |
| --- | --- |
| orchestration.scheduler_state | Scheduling, clarification and membership |
| orchestration.work_sources | Work sources and member credits |
| orchestration.draft_publication_intents | Draft intents |
| orchestration.draft_publication_events | Draft events |
| observability.reporting_events | Reporting |
| observability.operational_events | Operational events |
| observability.incident_transitions | Incidents |

The names resolve under the original search path in the original read-only repeatable-read transaction. Presence selects a schema stage. The subsequent session and schema verifiers still decide admission, including identity, ownership, isolation and effective access. A consistent older stage may legitimately omit newer objects. A broken current stage is denied. All seven expressions are evaluated, with no cross-checkout cache. The reduction is seven statements to one for this family only. Legacy runtime and migration-purpose opens follow their existing paths.

Before the adapter change, all 128 presence masks produced the same seven scalar answers and the same single-row vector on PostgreSQL 17.5 in PGlite. The committed SQL test also exercises migration stages, individual and multiple missing relations, temporary shadows, concurrent isolated catalogs, identity and privilege drift. Its 27 cases and the 28 .NET reader checks passed, exit 0. The SQL fixture executes catalog queries under its standalone fixture login while separately evaluating the runtime role's privileges. A separate native driver fixture covers real pooled portable/legacy checkouts and privilege drift. The sandbox denied the PostgreSQL IPC preflight before that test could run.

## Offline reproduction and evidence

From the candidate checkout, run the three additive entry points below. The SQL command takes the local pinned PGlite module. The independent suites live outside the protected acceptance registrations.

```bash
dotnet run -c Release --project tests/independent/recovery-tracing/RecoveryTracing.csproj
dotnet run -c Release --project tests/independent/persistence/RelationResults/RelationResults.csproj
node tests/independent/persistence/v041-relation-checks.mjs /private/tmp/v04-sqlcheck/node_modules/@electric-sql/pglite/dist/index.js
```

The focused tests passed on the combined production tree. The local before-and-after diagnostic uses the four existing baseline observations and runs the same four arms on the corrected revision. Compare telemetry ON minus OFF within the same observer mode, order and window. The first pair measures an ordinary worker, the reverse pair attributes SQL and callbacks. Order and instrumentation changed together between pairs. Neither pair independently demonstrates both-order CPU readiness. Full cumulative regression, native PostgreSQL, multi-process growth and formal acceptance are deferred to milestone closure.

## Registered pre-release persistence investigation

The historical 100-workflow arms returned roughly 30–33 million PostgreSQL tuples and recorded about 14,000–16,000 commits plus rollbacks per arm. The status and questions routes account for an estimated 779–996 full scheduling snapshot reads. These counts include successful read-only rollbacks and repeated tuple visits. The route estimate gives no direct attribution of tuple returns.

Before release, isolate each route, an eligibility read and a verified checkout on a synthetic two-tenant fixture at two history sizes. Record statement counts, per-table scans and tuple deltas, actual plan rows and buffers, transaction outcomes and observer overhead. Retain current-membership denial and financial consistency checks. Use those results to decide whether either route needs a bounded projection. Status APIs, hydration and schema architecture are outside this candidate.
