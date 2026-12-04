# Milestone H · Hardening and private release preparation

**Private draft.** [Receipt](../verification/milestone-h.md) ·
[Activation proposal](../governance.md#h-activation-review-proposal) ·
[Recovery](../deployment/recovery.md) · [Transport inventory](../architecture/cryptographic-inventory.md)

## Private V1 restoration prerequisite

Before any public release, run the [strict-governance restoration procedure](../development/private-v1.md#mandatory-restoration-before-public-release).
The active private V1 profile blocks `governance/development.py release`. A clean,
committed strict profile and independent exact-candidate enforcement receipt are
mandatory before the existing receipt consistency guard below. Public release still
requires explicit operator authorization. Private-plan remote enforcement is unverified.

## Release evidence guard

`scripts/check-release-evidence.py` accepts a bounded local JSON receipt. It
requires the exact repository, PR, base, head and test-merge tuple, three
successful Actions checks and a successful integrity check from a different,
operator-pinned App. It rejects duplicate JSON fields and duplicate check
names, and binds the integrity check's external ID to the expected scope.

The trusted arguments and receipt must come from independent operator
collection on current main. A candidate can fabricate JSON. Passing the
guard establishes consistency only. It conveys no merge authority, evidence
freshness, artifact authenticity or independent security attestation. Use the
trusted publisher and live review procedure in governance for those gates.
There is no network or settings integration in this tool.

The exact receipt envelope is `repository` and `pull_request` (positive
integer IDs), `base`, `head` and `merge` (lowercase Git SHA-1 object IDs),
and `checks` (four objects). Each check has `name`, `app_id`, `head_sha`,
`status`, `conclusion` and `external_id`. Copy the integrity external ID
as published. Use JSON null for the ordinary check external IDs, which are
outside the approval protocol. Retain IDs privately.

After authorisation, use a sanitized receipt and independently collected
values. The command exits 0 for consistency, 1 for rejected input and 2 for
invalid CLI usage.

```bash
python3 -I -B scripts/check-release-evidence.py "$receipt" \
  --repository "$repository_id" --pull-request "$pr_number" \
  --base "$base" --head "$head" --merge "$merge" \
  --integrity-app "$integrity_app_id" --actions-app "$actions_app_id"
```

## Repeatable synthetic benchmarks and reliability fixtures

Once execution is authorised, use the repo's .NET 10 SDK and a dedicated
local scratch directory with a canonical absolute path, trusted parents and
room for disposable queue files (on macOS resolve the `/var` prefix first).

```bash
dotnet run --configuration Release --file benchmarks/ManagementQueue.cs -- "$scratch"
```

The fixed queue-v1 workload uses 32 and 256 stable synthetic IDs, a warmup
and five isolated samples per size. It times synchronous durable admissions,
opening an existing queue, and synchronous drain writes. Per-operation
nearest-rank p50 and p95 are in milliseconds. Each reopen row represents one
measurement. Compare reopen across repetitions. The fixture asserts
capacity, replay, stop, canceled processing and retained pending and completed
IDs across close/reopen. Untimed checks exercise concurrent replay and refusal
to reopen a corrupt disposable snapshot. Discard the run if an invariant fails or the full
30 timed rows are missing. It calls the G queue library directly and neither
starts a worker listener nor uses a provider or database.

Save the CSV locally with candidate SHA, SDK/runtime, OS/architecture, local
filesystem and storage, load and power state. Run base and candidate with
identical conditions where both expose G's queue contract, and report all five
samples and the variation. Review changes in latency and tail behavior with
the operator before setting any regression budget. If the trusted base
predates G, record the first accepted G/H run as the initial baseline. There
are no timings or thresholds yet. Add separately authorised supervisor
interruption, HTTP/TLS tests, physical failure acceptance and B database
recovery timings before making end-to-end reliability claims. Measure native
macOS and Linux ARM64/x64 independently. G's Windows state adapter is still held.

## Private release gates

1. Accept the preceding candidates in dependency order. Run H's synthetic
   checks, repeat benchmarks on the reference Mac and target platforms, and
   exercise the recovery runbooks in disposable environments. Record exits,
   counts, target scope and integrity evidence separately.
2. Assemble candidate source and any approved packages or images in private
   scratch storage. Pin source and artifact identities, capture resolved
   SBOM and CBOM by target, map redistribution obligations and audit known
   issues. Record gaps against each artifact. See [third-party inventory](../../THIRD-PARTY-NOTICES.md).
3. Rehearse recovery and validate transport policy and supervisor lifecycle.
   Hold any target or security claim with missing acceptance evidence.
4. Review protected changes by exact bytes/modes and approve the governance
   bootstrap separately. Verify remote enforcement, check provenance and
   review freshness privately before relying on them for merge.
5. A release operator must approve the artifact set and signing/provenance
   method, and separately authorise publishing, deployment or visibility
   changes. No release or activation is scheduled by this draft.
