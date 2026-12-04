# T05 reflection-independent serialization repair

Baseline: branch `feature/t05-draft-publication`, clean tree at
`589f01b0ef0722b662116245f45fa13e596a2fc5`. Verification host: macOS ARM64,
.NET SDK 10.0.404. This is a bounded compatibility repair, not hosted publication
or full T05 deployment acceptance. Detailed logs remain local under
`diagnostics/t05-serialization/`.

## Authority and scope

The initial authorization required proposed fixture diffs to remain unapplied.
The operator subsequently explicitly authorized autonomous modification of tests,
fixtures and infrastructure with behavioral coverage preserved, and instructed
continuation without development-governance approval checkpoints. The two
serialization fixture diffs were then applied. The later stale migration-list
assertion was corrected under the same authority. This session-specific approval
does not change repository governance machinery or any product security control.
No commits, pushes, branches, hosted publication, live inference, database
mutations, provisioning or external spending occurred.

The [exact applied fixture patch](t05-fixture-compatibility.patch) includes all
three changed protected test files. The original two-file proposal is retained
locally. All other existing tests, registrations, expected values and fixtures
are unchanged. Immutable migrations and licensing files are unchanged.

## Root causes and implementation

- `DraftReviewManifest.Seal()` and `Report()` used anonymous objects with
  serializer overloads requiring inferred metadata. Internal typed v1 projections
  and generated metadata retain declaration order, names, GUIDs, default escaping,
  arrays, numeric check outcomes and uppercase SHA-256. Report checks still use
  stable ordinal ordering, including duplicate names.
- The T04 `EngineeringWorkflowStep.Bind()` policy digest has the same defect and
  is exercised before candidate staging/approval. A typed projection preserves
  its original property order, sorted sequences and nested action representation.
- `FileEngineeringCandidateStore` inferred metadata for both write and read.
  Generated metadata preserves bytes and the `t04-candidate:` content reference.
- `GitHubDraftPublisher` passed an anonymous object through `object` to
  `JsonContent.Create`, and parsed responses without explicit metadata. Its typed
  request and `JsonElement` context use Web defaults. The six request fields,
  validation, credentials, 30-second timeout, response-size setting, create claim,
  cancellation, reconciliation and fail-closed controls remain unchanged.
- `SchedulingJson` had **no resolver** at this baseline. Its strict unmapped-member
  policy and depth 8 remain unchanged. A generated context covers every existing
  root used by scheduling storage; all calls now use typed metadata. No database
  format, query, transaction, migration or schema was changed.

## Historical compatibility evidence

The new independent Python test creates a disposable SDK project with
`PublishAot=true` and `JsonSerializerIsReflectionEnabledByDefault=false`.
It executes managed code; this is not a native AOT publication test. It checks
fixed historical JSON vectors, exact byte round-trips through production metadata,
production digests, empty collections, escaped punctuation, non-ASCII and surrogate
characters, nullable exit codes and stable ordinal ordering. It also checks
candidate staging/readback, reference identity, all GitHub request fields and
response parsing, and strict persisted options/unknown-member rejection.

Historical vectors were generated in a separate `--reference` process using an
explicit reflection resolver and the original anonymous projections. That resolver
is confined to the test oracle; production and normal verification retain disabled
reflection defaults. Manifest and report hashes are pinned independently in the test:

| Vector | SHA-256 |
| --- | --- |
| Manifest v1 | `6343D5295A92E60E3888B1C0C115BBE56BDEDED83DBDE3BC68252A4014C3204E` |
| Report | `4E6BF2CC11476B23D0F8FD7FB34C447ECCF8B79548BFBE01BF42ACBD6D636815` |

Eight persisted vectors cover draft intents, publication events with and without
receipts, resource quantities/observations, member credits, work sources and
clarifications. All retained exact historical JSON bytes. This is offline codec
evidence, not fresh PostgreSQL integration evidence.

Reproduce the independent check:

```sh
python3 -I -B tests/independent/serialization/test_t05_serialization.py
```

Optional historical-oracle regeneration into a local directory:

```sh
python3 -I -B tests/independent/serialization/test_t05_serialization.py --reference diagnostics/t05-serialization/reference
```

## Fixture inspection and regression correction

`T05DraftPublisherChecks.cs` had two reflection-dependent operations: request
`ReadFromJsonAsync<JsonElement>` and response `JsonContent.Create(object)`.
The applied patch uses `JsonDocument` parsing and primitive JSON nodes/string
content. Scenarios, predicates, expected fields and values are unchanged.

`T05ExactApprovalChecks.cs` had two operations in one round-trip expression:
`Serialize(stored)` and `Deserialize<DraftPublicationIntent>`. Both now use a
fixture-local generated context. Its existing `PublishAot=false` directive was
not changed; unlike the publisher fixture, its default configuration did not
independently establish a reflection-disabled failure. ASP.NET endpoint behavior
was exercised under that existing configuration. No global setting was weakened.

The first cumulative run built successfully but failed
`MigrationTwoEmbedsRelationalAndPrivilegeBoundaries` in
`tests/Orchestrix.Persistence.Tests/PostgreSqlRepositoryTests.cs:266`.
The original contract required the exact ordered embedded list 1–7 plus immutable
checksums and migration-2 relational/privilege invariants. Actual IDs were 1–9;
8 and 9 already existed in the baseline. Serialization changes cannot change
that list. The stale list stopped persistence regression (86/87), not a database
operation. Removing T05 migrations would break the existing publication design;
weakening the assertion to an unconstrained count would lose coverage. The chosen
repair extends the exact expected list to 1–9 and its description. Checksum and
privilege assertions are preserved. Risk: this accepts the baseline's two T05
migrations as expected, without claiming their live deployment has been verified.
The focused persistence rerun passed 87/87, exit 0.

## Verification results

| Command / check | Exit | Actual result |
| --- | --- | --- |
| `dotnet build src/Orchestrix.Worker/Orchestrix.Worker.csproj --no-restore -m:1` | 0 | 3 projects; 3 warnings, 0 errors |
| Independent historical oracle (initial file-app form, `--reference`) | 0 | Historical vector files generated; no tests claimed |
| `python3 -I -B tests/independent/serialization/test_t05_serialization.py` | 0 | 1 Python test containing 25 passing compatibility checks; 0 failed/skipped |
| `dotnet run --file tools/OrchestrixHost/tests/T05DraftPublisherChecks.cs` | 0 | 2 reported scenario groups, plus in-flight cancellation; no assertion-total claim |
| `dotnet run --file tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs` | 0 | 1 reported end-to-end scenario group; no assertion-total claim |
| `dotnet run --file tools/OrchestrixHost/tests/T05BuildReviewChecks.cs` | 0 | 10 checks passed |
| `dotnet run -c Release --project tests/Orchestrix.Workflows.Tests` | 0 | Silent harness completed its admission/recovery, launch-spec and Converse checks; no printed count |
| `dotnet run --project tests/Orchestrix.Persistence.Tests --no-restore` | 0 | 87/87 passed after the stale-list correction |
| `bash scripts/verify-milestone-offline.sh` (final) | 0 | 14 projects, 2 build warnings, 0 errors; 416 tests passed, 0 failed/skipped |
| `python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj` | 0 | Core dependency check passed |
| `python3 -I -B governance/integrity.py --base 589f01b0ef0722b662116245f45fa13e596a2fc5 --worktree` | 1 | Exactly the three authorized protected fixture changes; no other protected difference |
| `git diff --check`; reverse-check of the recorded fixture patch | 0 | Clean whitespace and patch matches applied bytes |
| Baseline byte comparison of migration/licensing files | 0 | 22 files identical, including root LICENSE and all SQL migrations |

The final 416 regression tests comprise application 231, persistence 87, context 6,
managed tools 8, routing 10 and PostgreSQL scripts 74. The summary script prints
only application/persistence/script totals; the other suite counts were read from
the full log. Focused repeats are not added to cumulative totals.

Final solution build warnings are two NU1510 emissions for the existing Hosting
package. The initial production build also emitted existing CA1416 warnings for
Unix file modes in candidate storage and QueueState. The isolated historical oracle
compiles with two IL2026 and two IL3050 warnings, retained without suppression;
its reflection branch is not used in ordinary compatibility verification. Existing
fixture CS9124 and Unix CA1416 warnings also remain. No compiler error remains.

The first raw integrity invocation used a shortened commit ID and returned 2;
rerunning with the exact baseline returned 0 before authorized fixture edits and
1 afterward. The final raw exit 1 is not relabeled as a clean integrity pass.
Session authorization and matching applied diffs are a separate local disposition.
No governance checker, approval workflow or permanent policy was changed.

The new harness's initial packaging attempts failed on a leading shebang newline
and macOS `/var` versus `/private/var` temporary-path aliases. These were failures
of a newly authored harness, not existing behavioral regressions. The final harness
resolves its temporary directory and uses a disposable SDK project. No warning was
suppressed and no production setting changed to address either problem.

## Independence, documentation and remaining limits

No new package, provider-specific or platform-specific dependency was introduced.
GitHub remains inside its adapter; existing Unix-only candidate storage is retained.
No new default was introduced; configurable subscription-first/native macOS defaults
are preserved. The Core dependency check passed. No new security issue was found.
The existing candidate-store Windows limitation and Unix analyzer warnings remain.

README installation/startup entries were checked against existing scripts/projects;
commands and composition did not change. README, ROADMAP, CHANGELOG, canonical
context, T05 implementation, architecture overview and troubleshooting were updated.
Architecture diagrams, configuration, default profile and portable hosting guidance
were reviewed; no flow, trust boundary, configuration or deployment change requires
a diagram or adapter rewrite. ADRs 0016, 0017, 0020, 0021 and 0029 were reviewed and
remain unchanged. The implementation decision is explicit typed generated metadata,
within the operator's specified approach; no material new architecture was chosen.

Fresh evidence is limited to macOS ARM64 managed execution. Native AOT publishing,
Linux/Windows execution, real PostgreSQL integration, Docker containment and hosted
GitHub remain unverified in this repair. Existing management endpoints still use
their existing JSON configuration; this is not a claim of whole-host AOT readiness.

## Changed files

- `CHANGELOG.md`
- `README.md`
- `ROADMAP.md`
- `docs/architecture/overview.md`
- `docs/implementation/milestone-t05.md`
- `docs/project-context.md`
- `docs/troubleshooting.md`
- `docs/verification/t05-fixture-compatibility.patch`
- `docs/verification/t05-serialization.md`
- `src/Orchestrix.Core/DraftPublication.cs`
- `src/Orchestrix.Core/EngineeringWorkflow.cs`
- `src/Orchestrix.Core/WorkflowJsonContext.cs`
- `src/Orchestrix.Persistence.PostgreSql/PostgreSqlSchedulingStorage.cs`
- `src/Orchestrix.Persistence.PostgreSql/SchedulingJsonContext.cs`
- `src/Orchestrix.Worker/Workflows/FileEngineeringCandidateStore.cs`
- `src/Orchestrix.Worker/Workflows/GitHubDraftPublisher.cs`
- `tests/Orchestrix.Persistence.Tests/PostgreSqlRepositoryTests.cs`
- `tests/independent/serialization/test_t05_serialization.py`
- `tools/OrchestrixHost/tests/T05DraftPublisherChecks.cs`
- `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`
