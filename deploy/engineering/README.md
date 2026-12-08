# Engineering catalog

Set `ORCHESTRIX_MANAGEMENT_ENGINEERING_FILE` to the absolute path of an operator-owned catalog when starting the durable management service. The [example](catalog.example.json) is a template. Replace its synthetic identities, repository location and placeholder commit with a workspace, registered work source and exact commit under operator control. Keep settings, their ancestor directories, the Git executable and the bare object store outside untrusted workspaces. Use a separate private output directory. The resource limits enforced by the scheduler must include global and provider concurrency and adequate output token capacity. Member entitlement must be current.

The catalog keys the issue by workspace, connection, container and current task revision. Runtime requests contain no authoritative provider choice, file paths, check commands, price or permissions. The worker resolves current task/owner/delegate, reads only granted regular UTF-8 blobs at the configured commit and rechecks membership and revision. Each blob identity is verified against its Git object hash. Symlinks, tree entries, submodules, path traversal, alternates and unavailable or oversized content fail resolution. Existing regular files are the only writable paths. Each source is bounded to 32 KiB, the aggregate to 64 KiB, and the final serialized request to 96 KiB. A changed catalog file on restart changes the policy revision and prevents replay of old work under new grants.

Optional `draftTarget` contains `repositoryId`, `repository` (owner/name), `targetBranch` and `reviewers` (explicit workspace principal UUIDs). This selects review/preparation authority without a publishing credential. With this target and `includePriorDraftEvidence: true`, the resolver can include up to four of the current reviewer's prior exact draft-approval receipts for the same workspace, task, task revision, repository, base commit and branch, from the preceding 30 days. Only approval, diff and check-report digests plus the timestamp enter the prompt. The approval remains historical data. No cross-task knowledge promotion is implemented here.

The V1 catalog supports the following subscription and rehearsal profiles. Version 2 adds qualified inference. The optional Apple registration reports its outstanding qualification gates. `subscription-first` selects the actual Codex adapter descriptor and registers its lazy factory disabled. Startup reports the concrete preventive controls that are unavailable without connecting to Codex. All workflow modes are denied before context acquisition, pricing, routing, provider discovery or execution. This reference registration cannot fall back to a paid route or the rehearsal route. The offline acceptance profile is `offline-rehearsal`. It registers a pure in-process synthetic recipient with no network client, child process, provider credentials, host filesystem operations or billing path. It has a fixed model identity, deterministic responses and UTF-8-byte units for synthetic metering. The routing comparator exercises the installed recipient's two reference response shapes. Operational evidence from this route covers the scheduler, pipeline and data boundaries. It cannot measure the engineering quality, token use, cost, latency or safety of a real model. Missing or unsupported profile data is denied. There is no automatic fallback from a subscription to this profile or from either profile to a paid account.

## Selecting a qualified inference deployment

The backlog/authority resolver, immutable source reader, workflow definitions, allowed paths, bounded checks and versioned candidate protocol are independent of a vendor. Selecting a real transport additionally needs a trusted registration and recipient-specific request encoding, model evidence, independent quality observations, metering and enforceable funding limits. The rehearsal estimates and measurements apply only to its built-in recipient. The subscription profile performs no model or quota discovery and supplies no current production routing score. It cannot draw on the rehearsal comparison or its zero-dollar quote. Set `profile` to `subscription-first` in a separate server-owned catalog to inspect this denied registration under the configured durable management service. The same management command starts both profiles (`dotnet run --project src/Orchestrix.Worker -- manage`); see [installation](../../docs/installation.md) for required management identity/DB configuration.

The shipped V2 profile `qualified-inference` requires `gateways.evidenceFiles` (trusted qualification paths) and `gateways.runs` (operator-issued grants). Configure the independent public verification key through `ORCHESTRIX_ENGINEERING_GATEWAY_TRUST_KEY`. Each grant supplies `run`, `member`, `task`, `revision`, `mode`, `provider`, `model`, `funding`, `recipient`, `qualificationSha256`, `maximumRunUsd` and `expiresAt`. Use the exact registered identity, signed qualification digest and funding enumeration. A Build grant covers at most four capped inference calls. Analyze and Assist grants cover one. Set the run ceiling to that count times the per-call ceiling (zero for local). Grant and deployment expiry must cover the 30-second call. The scheduler separately checks workspace and member limits and holds at dispatch. A catalog can grant a different route to each run. The client implements a specific HTTPS protocol that the receiving service must enforce. [Qualification format, scoped credential and wire protocol](../../docs/deployment/qualified-inference-gateway.md)

For an isolated local-model deployment, an operator could provision a verified engine and digest-pinned inference image with embedded, provenance-checked weights. A candidate adapter would start a single-request stdio process with no host mounts, credentials, network, image pulls or daemon socket in the workload. Bind executable, socket, engine identity, image and model measurements, resource bounds, tokenizer, allowed operations and tested negative controls to an independently verified deployment receipt. Test reconfiguration, cancellation, CPU/memory/process/output limits, child cleanup and interrupted metering; deny mismatches before transmitting any prompt. A receipt for a port number, a loopback address or a Boolean assertion of isolation is insufficient. This is a proposed acceptance design; no local model image, sandbox policy or external service is installed or enabled by this catalog.

Subscription-backed coordinated execution additionally requires independently demonstrated prevention of disallowed filesystem, process, network, tool, credential and financial effects, including additional usage credits. Those controls remain unresolved on the reference Codex runtime. No live run should be attempted while they remain unresolved.

## Start and use the local rehearsal

Provision the existing workspace-management TLS, identity, source registration, credits, capacity and portable test database settings in a disposable environment. Set `ORCHESTRIX_MANAGEMENT_CLARIFICATION_DB=portable-test-loopback` and `ORCHESTRIX_MANAGEMENT_ENGINEERING_FILE` to the validated private catalog file. Run `dotnet run --project src/Orchestrix.Worker -- manage`. The executable owns composition and the worker pump. With the authenticated engineer CLI session described in the [CLI guide](../../tools/OrchestrixCli/README.md), select the workspace, then:

```text
task list
run start TASK_UUID RUN_UUID Analyze
questions list
questions answer RUN_UUID ANSWER_FILE
run show TASK_UUID RUN_UUID
run output TASK_UUID RUN_UUID
```

Use a fresh run UUID for Assist or Build. For the JSON rehearsal, the ticket description encodes an object containing path, property and value. The authorized existing regular file must contain that string property. Independently configure its expected target value in the verification policy. After Build completion use `candidate show TASK_UUID RUN_UUID` and `candidate manifest TASK_UUID RUN_UUID`. The local Git target and reviewers are optional trusted configuration. A configured target must still match the approved base. The publisher is absent in this profile even if a human signs off on a manifest. Keep all tokens off command lines.

For the isolated reference procedure including seeding and clean startup, use the installed-runtime suite registered by `python3 -I -B scripts/verify-v02.py --list`. Its generated credentials, task, repository and test records are disposable. Detailed local diagnostics stay outside source control.

## Version 2 source proposals

Use catalog `version: 2` with individually approved source paths and one server-owned check. The management and CLI commands above also apply to this version. The pre-existing version 1 catalog and publication manifest remain supported. The following fragment replaces the version, path, check and JSON-property settings of the example catalog:

```json
{
  "version": 2,
  "readPaths": ["src/ranges.py"],
  "writablePaths": ["src/ranges.py"],
  "checks": ["python-range-cases"],
  "pythonRangeCheck": {
    "path": "src/ranges.py",
    "function": "in_window",
    "cases": [
      {"value": -1, "lower": 0, "upper": 2, "expected": false},
      {"value": 0, "lower": 0, "upper": 2, "expected": true},
      {"value": 1, "lower": 0, "upper": 2, "expected": true},
      {"value": 2, "lower": 0, "upper": 2, "expected": false}
    ]
  }
}
```

The trusted verifier reads the entire candidate module in memory. It accepts a single `def in_window(value, lower, upper):` (the configured function name starts with `in_`) and a return expression consisting of two integer comparisons. Chained comparisons or two comparisons joined by `and` are supported. It checks the expected Boolean result for each of 1–64 distinct operator-defined inputs. Different equivalent expressions can pass. Any additional statement, non-ASCII content or module exceeding 1,024 bytes fails. Evidence covers those examples, grammar and file bytes. It does not establish arbitrary Python runtime behavior.

For other existing source files, set `checks` to `["source-sha256"]` and supply `expectedSourceSha256`, an object mapping **each** writable path to an independently approved 64-hex-digit SHA-256 of the complete expected file. Omit `pythonRangeCheck`. This policy verifies exact approved bytes. It supplies no compiler, test execution or semantic-equivalence evidence. A task requiring those controls remains ineligible until a trusted backend supports its checks.

The model receives an exact response contract for whole-file replacements. The top-level keys are `version` (2), `baseRevision`, `policy` and `edits`. Each edit contains an exact authorized `path`, that blob's `beforeSha256` and replacement `utf8`. The policy digest binds the run, task revision, repository, base, paths and check definition. The parser bounds the encoded proposal to 32 KiB and 32 unique existing files. The shipping rehearsal's 8 KiB output limit is tighter. The reader accepts Git mode 100644 and verified object bytes. Mode changes, file creation/deletion and uninterpreted fields have no representation. Version 2 restricts granted paths to individual regular source files under `src/` with extensions `.py .cs .go .rs .java .js .ts .tsx .jsx .cpp .c .h .hpp`. It rejects restricted names including common credential, governance and test assets. Operators must review each granted immutable blob for sensitivity and authorize disclosure separately. A permitted filename cannot establish that its contents are safe to disclose.

The offline source rehearsal takes a ticket such as `{"operation":"include-lower-bound","path":"src/ranges.py","function":"in_window"}` and a baseline function that returns `lower < value < upper`. Its synthetic author derives the changed comparison from the ticket and authorized source. Its independently dispatched deterministic reviewer compares the proposed change with the requirement. A provider-independent proposal can replace approved files irrespective of that fixture's supported operation. No model reasoning or candidate process is exercised by these checks.

## V03 engineering profiles

The version 2 catalog supports scoped context, optional disjoint parallel authoring and per-stage qualified routes. For remote fixtures and production services, an independently signed TLS trust anchor can be scoped to one registration. Configure `ORCHESTRIX_MANAGEMENT_ENGINEERING_WORKERS` to control polling concurrency separately from model capacity. Inspect `run graph TASK RUN` in the CLI or **Stage graph** in the portal. A changed catalog, base or envelope can prevent replay against an already admitted prompt. Drain or reconcile in-flight historical jobs before a catalog upgrade. Never resubmit an unknown provider effect.

[Route settings, strategy names and fallback](../../docs/verification/v03-routing-and-scheduling.md) · [Context settings](../../docs/verification/v03-context-intelligence.md) · [Parallel source configuration](../../docs/verification/v03-multi-agent-coordination.md) · [Provider protocols](../../docs/verification/v03-provider-contracts.md)

The optional direct Docker Build backend requires a dedicated approved engine and a private durable ownership directory. The Windows-hosted executor requires the matching guest broker and Worker because the executable check frame carries its exact operation digest. [Recovery and qualification](../../docs/verification/v06-focused-recovery.md)

The supervised Windows guest also supports an optional strict hybrid profile
with a pinned OpenSSH executable and dedicated private evidence path.
[Guest transport settings and native gates](../../docs/deployment/v06-approved-mechanisms.md#https-and-the-management-hop)
