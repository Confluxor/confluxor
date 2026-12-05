# V03 multi-agent coordination

## Implementation and evidence

| V01 gap | Shipped runtime path | Local scenario | Remaining gate |
|---|---|---|---|
| G-RUN-055 / R-RUN-055 | Stock engineering catalog → generated Build → separate scheduler jobs per role → immutable responses → fan-in → candidate | Two real concurrent invocations of local protocol test doubles for distinct qualified recipients. The test blocks both responses until it observes two durable dispatch intents and a pending reviewer. | Installed PostgreSQL and deployed environment gates are tracked separately. |
| G-RUN-056 / R-RUN-056 | Source proposal reconciliation → independent reviewer → bounded revision → repeated mandatory checks → exact candidate | Accept disjoint proposals, reject a coauthor writing the other author's path, cancel with effects in flight and restart after an unknown paid response. Existing source review scenarios exercise revise, reject and post-review verification failure. | Real-world reasoning quality and upstream preventive qualification require deployment evidence. |

The management endpoint for the authenticated requester is `GET /api/v1/workspaces/{workspace}/backlog/{task}/runs/{run}/graph`. It reads a consistent scheduler snapshot and current backlog authority. Build stages expose prerequisites, state, provider, known model, work and dispatch identity, input digest, resource holds, confirmed use and settlement identity. Analyze and Assist each expose their one stage. A dispatch with a context receipt includes its source references and exact prompt digest. Older persisted jobs can lack model and context metadata. No model response or credential appears in this view. The standalone CLI exposes `run graph TASK RUN`.

```mermaid
flowchart TD
  A[Clarified Build and committed base] --> P[Author · first path grant]
  A --> S[Coauthor · second path grant]
  P --> C[Check partitions and construct combined candidate]
  S --> C
  C --> T[Deterministic checks on combined bytes]
  C -->|Invalid or conflicting proposal| X[Reject Build]
  T --> R[Independent review on exact candidate and report]
  R -->|Accept| V[Repeat required checks and seal exact candidate]
  R -->|Request revision once| U[Author revision]
  U --> Q[Checks and independent revision review]
  Q -->|Accept| V
  R -->|Reject| X
  Q -->|Reject or request another revision| X
  V --> H[Exact human publication approval]
```

Each provider box is a separate scheduled effect. A cancellation fences new work. An unacknowledged effect retains its financial exposure until authoritative settlement. The graph can represent different providers for each stage. The serving vendors may be the same. Independence here covers separately scheduled invocations with immutable, server-prepared inputs and a separate deterministic verifier. No claim of model-level correctness follows from session separation.

## Configuration

The following fragment belongs to a version 2 source catalog. Configure the exact expected digest for each writable file or another supported verifier compatible with the declared writable set.

```json
{
  "readPaths": ["src/parser.py", "src/bounds.py"],
  "writablePaths": ["src/parser.py", "src/bounds.py"],
  "parallelAuthorPaths": ["src/bounds.py"]
}
```

For mixed recipients, add a role-specific entry to the qualified gateway `runs` configuration alongside the default Build grant for the same run, member, task and revision. Set `role` to `coauthor` in that entry. The qualification digest, recipient, model and funding must match that deployment. Every entry must carry the same whole-run monetary limit covering all allowed stages, including the conditional revision pair. Omitting a role-specific entry uses the existing authorized default. An expired explicit role grant cannot be replaced by a default grant. Default, non-parallel builds still use one author and an independent reviewer.

## Verification boundaries

The registered `sdk-Workflows` executable invokes `ParallelAuthorJourney.cs` via `QualifiedCatalogJourney`. The nested scenarios use real Git objects, the stock catalog and workflow services, the real gateway protocol serializers and concurrent synthetic HTTP handlers. The fixture uses process-local transactional and execution-history storage. A reusable helper registering this test is part of the existing suite. Neither the number of nested assertions nor the number of provider responses adds a top-level regression suite.

The complete installed-worker evidence and separate acceptance gates belong to the [runtime acceptance ledger](v03-runtime-acceptance.md). See [ADR 0038](../adr/0038-bounded-engineering-stage-graph.md) for topology, compatibility and limits. Stage model choice and non-overlapping writable sets are operator policy. Autonomous decomposition into arbitrary DAGs is outside this implementation.

## Focused execution record

The private V03 working tree was based on `5ed58726ea5aa8035847f14259e37fb9186cb174`. The following local commands built seven project outputs and ran the registered workflow executable. Both exited 0. The build reported three warnings and zero errors. Warnings included package and audit-cache diagnostics. The executable printed the four passing parallel scenarios and its final `PASS Workflows scenarios completed` marker. Each parallel scenario requires an actual rendezvous at two independent synthetic inference handlers. The current release candidate's revision and complete regression receipt are recorded separately in the runtime ledger.

```sh
dotnet build tests/Orchestrix.Workflows.Tests --no-restore --disable-build-servers -m:1 --verbosity minimal
dotnet tests/Orchestrix.Workflows.Tests/bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll
```

An early cancellation scenario expected an outstanding charge after its synthetic provider had already returned valid terminal billing evidence. The accounting code correctly recorded that charge. The fixture now observes the holds while both replies are withheld and deliberately loses the paid acknowledgement to exercise uncertain-outcome recovery. The separate successful scenario retains the actual-charge assertion. A passing run confirms all four cases. Transient builds during parallel implementation included missing adapter/test types, missing restore assets and corrected compile diagnostics. The final whole-tree gate covers all changes together.
