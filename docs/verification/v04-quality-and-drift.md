# V04 engineering quality, comparison and drift

The native quality and provider views read membership-bound durable scheduler checkpoints, materialized dispatches, execution completions, settlement references and parsed engineering review evidence. The window selects parent admissions. All children of included runs belong to that cohort. Values can change as an open run matures. The API supplies numeric numerators, denominators, eligible populations, missing coverage and definitions. Workspace operational quality requires at least five distinct tasks and three requesters. Daily technical trends apply these gates independently. Human follow-up, confirmed regressions, adoption, correction and frozen team releases are served by the T08 reporting service.

| Indicator | Numerator / denominator and unknowns |
| --- | --- |
| Provider response success / timeout | Dispatches with a persisted Succeeded / TimedOut provider status, respectively, divided by dispatches with a recorded status. Missing status is counted. Coordinator acceptance and candidate quality are independent. |
| Candidate evidence | Generated Build runs with a terminal verified-candidate or failed-verification artifact receipt / all admitted Build runs. Open, cancelled and rejected runs remain in the denominator. |
| Required checks pass | Positive generated verification receipts / positive plus explicit failed-verification receipts. The engine validates the whole required check set before writing a positive receipt. Historical non-generated artifacts are outside this measured population. |
| First-pass verified | Runs passing required checks and independent review without a materialized revision dispatch / all admitted Build runs. An unavailable verification receipt is separately counted. |
| Review acceptance, rejection, requested revision | Counts for each parsed disposition / all valid decisions, plus invalid or missing dispatch evidence. Invalid review replies have a separate ratio. Findings totals distinguish info, warning and error. No text, path or response is stored in the analytics receipt. |
| Revision, clarification, answered question | Build runs with actual revision dispatch, opened clarification, or answered clarification / all Build admissions. These count observed intervention types. Manual labor outside the recorded workflow remains unknown. |
| Failure / cancellation | Explicitly rejected or failed terminal parent / all Build admissions, and cancelled parents / all Build admissions. A running task contributes to neither numerator. |
| Missing verification evidence | Admitted Build runs lacking a qualifying verification receipt / all Build admissions. This includes unfinished runs. |
| Publication | Build runs with an exact approved manifest and matched published receipt / all Build admissions. Human-confirmed acceptance and regression maturity use the T08 outcome view and its definitions. |

`EngineeringWorkflowService.GeneratedBuild` records its actual parsed review and severity counts against a terminal independently dispatched reviewer, pinned workspace/task/run and candidate digest before accepting or revising that proposal. Equivalent replay is idempotent. Conflicting evidence fails closed. Earlier revisions without review receipts preserve missing coverage. Model output, syntactic validity, independent review, required checks, human acceptance and publication have distinct evidence.

## Model comparisons

The provider dashboard compares **attempted serial author stages** on the same task and revision, repository base, comparable input digest, execution limit and verification fixture. The engine constructs the comparable digest from the trusted verifier policy, writable inputs, stage prompt and evidence. Multiple qualified identities must occur in the same cohort. A row identifies the model revision, provider, number attempted, missing verification outcomes, verified and failed outcomes, mean known charge and tokens, and nearest-rank p50/p95 measured coordinator duration. Qualified runtime identity also binds recipient, endpoint and independent assessment. Historical records without model revision evidence stay unknown. A sample below the deployment's decision minimum warrants investigation only. A parent verification outcome measures the combined author/reviewer/system result. This attribution cannot isolate the model as its cause.

## Drift rules

Use the versioned [incident policy API](v04-alerting.md). A baseline policy includes a task UUID, trusted comparable input digest, provider, model, actual model revision, qualified runtime version digest, reserved output limit, funding, reference interval, metric version, reference value and sample count, expected variation, directional threshold and validity end. The server recomputes the reference sample before accepting an update. At least five complete matched examples are required and the operator may set a higher minimum. A rule may target quality, first-pass verification, paid cost, output tokens, coordination latency, output tokens per coordinator second, routing share, input budget bytes or provider failure rate. Coordinator throughput includes overhead. Input budget measures the configured capacity at dispatch. Both differ from inference-only throughput and bytes actually retrieved.

The current interval starts after the reference interval. Identity changes, incompatible inputs or execution limits, stale baseline, missing values or insufficient samples prevent a confirmed comparison. Otherwise the directional difference is compared with the versioned expected variation and threshold. A change beyond variation is possible drift. Reaching threshold is a confirmed **rule breach in that measured cohort**. It supplies no causal or statistical confidence guarantee. No routing promotion follows. Per-run evidence remains available through the authorized investigation view.

Synthetic checks exercise quality, cost, latency and routing changes, missing data, altered identity and incomparable inputs. `OperationalDriftChecks` uses ten fixture attempts with seven on the target provider and validates denominators before classifying a change. No real provider drift observation is recorded.

```sh
dotnet run --project tests/Orchestrix.Observability.Tests -p:BuildInParallel=false
dotnet run --project tests/Orchestrix.Workflows.Tests -p:BuildInParallel=false
```

See the [runtime receipt](v04-runtime-acceptance.md) for exact candidate and environment results.
