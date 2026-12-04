# Optional outcome reporting configuration

Scoped local implementation and acceptance are complete; live deployment remains gated. This example is synthetic, is not
loaded automatically, and grants no aggregate, named, write or export capability.
Use only identities already verified in the selected workspace. Never put credentials,
real ticket text, source code, names or secrets in reporting settings or metadata.

Reporting is disabled unless `ORCHESTRIX_MANAGEMENT_REPORTING_FILE` is set to an
absolute path to a validated public settings file. Workspace management and durable
PostgreSQL reporting storage must also be composed. Apply additive migration 10
(legacy) or 1010 (portable) through the existing migrator, never the runtime identity.
The new `observability.reporting_events` table permits runtime SELECT/INSERT/DELETE
for optional evidence retention; UPDATE and broader privileges remain forbidden.
No existing migration or execution/financial table permissions are changed.

The file records a versioned policy per workspace. `notice` and `audience` are opaque
references to the operator's published privacy notice and intended audience; publish
and review those actual notices before live team reporting. Explicit `humans`
classification distinguishes human, service and unknown provenance. `syntheticRuns`
excludes known test runs. Missing classification remains unknown. `metering` can
bind an actual persisted attempt ID to a reviewed opaque model/metering regime;
it never supplies token totals. Without verified regime identity the efficiency
ratio remains unavailable. Do not infer historical model identity from current
provider settings. Configuration changes require reviewed recomposition/restart.

Self reads use current workspace and task rights. Grant entries may separately enable
`aggregate`, `named` (an explicit principal list), `confirm`, `correct`, `annotate`,
`export` or `redact`. Administrator title alone gives no named reporting rights.
Export also requires workspace `exportEnabled`. HTTP identities need `report:read`
for reads or `report:write` for mutations; existing `workflow:run` user tokens remain
compatible but are not required for report-only callers. These OAuth scopes never
replace configured reporting grants and current product authorization.

Reports use Monday-to-Monday UTC weeks. Eligibility requires 24 accumulated eligible
hours by default; unknown human classification is not silently included. Outcome
cohorts use first admission across retries/mode switches, not settlement dates.
Normalized input plus output includes cache/reasoning only once. Partial usage,
unknown/incompatible regimes and zero accepted tasks suppress the comparable ratio.
A successful job or published PR does not imply human acceptance.

Aggregate disclosure is deliberately conservative. Minimum people applies to actual
contributors and nonempty subgroups, not just total workspace membership. Sparse
reports are suppressed entirely. The first permitted weekly release is frozen;
changed metrics, corrections, policy or redaction suppress subsequent disclosure
rather than exposing a precise before/after difference. Exports reuse that exact
release. Self counts remain usable below thresholds without peer information. Thus
the pure canonical 6/10 and 3/4 arithmetic can be correct while an aggregate with
only four repeat-eligible people is withheld by the disclosure boundary. This is
not differential privacy or a personnel evaluation system.

Retention expires whole optional logical evidence streams when their oldest record
expires, including later corrections, to prevent indefinite retention of old payloads.
Redaction removes reporting visibility, not immutable accounting/execution history.
Current resource rights and redaction are rechecked during reporting operations.
Refer to the final acceptance receipt for exact concurrency and platform limits.

## API and CLI

All paths are beneath `/api/v1/workspaces/{workspace}/reports`:

| Operation | Route |
| --- | --- |
| Own weekly report | `GET /self?week=YYYY-MM-DD` |
| Permitted aggregate | `GET /aggregate?week=YYYY-MM-DD` |
| Explicit named grant | `GET /members/{principal}?week=YYYY-MM-DD` |
| Scoped task evidence | `GET /tasks/{task}` |
| Human outcome/correction | `POST /tasks/{task}/outcomes` |
| Reviewed intake/cause/follow-up metadata | `POST /tasks/{task}/signals` |
| Reporting redaction | `POST /tasks/{task}/redactions/{operation}` |
| Allowed frozen aggregate export | `GET /export?week=YYYY-MM-DD` |

Custom filters and client cutoffs are rejected. Responses expose state, scope,
period, freshness, denominator, coverage and suppression. No raw provider payload is
part of this API. Outcome confirmation is separate from publication approval.

The existing standalone CLI supports `report self WEEK`, `report aggregate WEEK`,
`report member PRINCIPAL WEEK`, `report task TASK`, and interactive
`report outcome TASK FILE`, with existing table/JSON output options. Outcome JSON
contains `operation`, `expectedRevision`, `run`, `candidateDigest`, `reportDigest`,
`disposition`, `supersedes`, and optional boolean `materialRework`. Digests and
supersedes may be null only when the applicable contract permits. Submission numbers
are server-derived. Copy current exact values from the task evidence response; do not
invent a candidate or treat a PR URL as acceptance. Machine sessions cannot submit
human outcome confirmation. No token belongs in this file.

The optional team portal shows four fixed weekly periods, accessible tables and
charts, and up to five deterministic suggestions. Reporting failures do not alter
workflow review or execution controls; session revocation clears all cached state.
The API and CLI work with no portal deployed.

## Extension boundary

Versioned Core signal, confirmation, projection/metric, coaching and aggregate-sink
contracts permit future adapters. The synthetic aggregate sink fixture is an offline
interchange contract, **not** a Jellyfish API or live vendor connector. Before any
vendor integration, independently establish its current contract, tenant entitlement,
units, allowed fields, retention/deletion, idempotency and revocation using an approved
test tenant. No external telemetry is transmitted by this package.
