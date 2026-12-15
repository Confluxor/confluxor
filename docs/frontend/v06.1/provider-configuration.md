# Enrolled provider and model configuration

Installation administration at `/console/admin` can inspect approved provider and model configurations and select an exact configuration for the next Worker start. The read at `GET /api/v1/platform/provider-configuration` and all changes require `installation.providers.configure` and `platform:providers:configure`, plus the independently scoped provider and engineering read grants. A change also requires the corresponding engineering stage, activation or rollback grant and scope. The existing provider registry and metadata discovery APIs retain their own independent authority.

Enroll exact stock configuration files and activate their inventory digest as described in [Engineering generations](../../deployment/managed-engineering-generations.md). The operator owns independently approved artifacts, signature anchors, epoch custody and any new recipient, endpoint, model or funding mechanism. The supported management operation chooses a complete existing generation. It may change registrations, model versions, enrolled per-run role and fallback bindings, and their limits as a unit. The API takes no origin URL, endpoint, credential value, path or executable. Per-model editing and arbitrary endpoint enrollment require separate independent qualification and operator authority.

## Selection lifecycle

| CLI command after `platform provider-config` | Worker operation |
| --- | --- |
| No additional arguments | Read inventory, current journal version, loaded version, configured running generation, next selected generation, exact rollback targets and safe metadata. A deployment without an enrolled inventory reports deployment ownership. |
| `plan VERSION INVENTORY GENERATION` | Verify the exact expected journal version, inventory, candidate and current evidence. Return a deterministic plan digest over these inputs and the candidate catalog revision. No state changes. |
| `stage OP VERSION INVENTORY GENERATION PLAN` | Stage that exact enrollment using the plan digest. A successful stage makes the exact candidate available for selection and performs no runtime effect. |
| `activate OP VERSION INVENTORY SOURCE` | Select the staged version for the next Worker start. The view retains the running generation until normal supervisor startup loads the approved files. |
| `rollback OP VERSION INVENTORY SOURCE` | Select an eligible previously activated selection, or version zero for the approved deployment default. The response identifies the exact selected destination and revision. |

Plan, stage, activate and rollback are JSON POSTs under the resource root. Requests use `version: 1`, `expectedVersion` and `expectedInventory`. Planning and staging require `generation`; staging also requires `operation` and `planDigest`. Activation and rollback use the existing exact generation transition shape with `operation`, `sourceVersion` and `generation: null`. A new change returns 201. An exact authorized retry returns the earlier 200 result and does not append another event. A stale version, conflicting reuse or changed plan returns 409. An unenrolled or newly ineligible selection returns 422. Repeating a plan after any concurrent change requires the new exact version.

The stock engineering and provider configuration routes share one generation ledger and the same eligibility checks for new selections. A signed route must still match the pinned qualification in an enrolled run grant, the signed file must pass the existing independent verifier, and retained qualification status and credential epoch must remain current. Recheck eligibility inside the durable transaction before commit. The Worker repeats stock catalog and signed route validation on restart. Broader engineering authorization cannot bypass the qualification check by using its alternate route. Previously committed exact retries return their existing receipt even if qualification later expires. Replay does not select another configuration.

Each enrolled profile can show safe provider and model labels, exact signed model revision if available, signed input/output limits, supported pure inference, aggregate enrolled role names and whether a fallback grant is in the profile. The funding, execution location and credential mechanism describe the approved registration independently. The response omits endpoint, recipient names, credential contents, workspace and run identifiers. A configured role in this read supplies no run authority. Provider enablement is shown separately from the global dispatch switch and the per-provider stop list. The scheduler, route qualification, bounded dispatch, individual fallback and financial fences still decide whether each exact run can execute. Staging, activation and rollback make no provider call and do not spend funds.

```mermaid
flowchart LR
  O[Operator-approved inventory and signed evidence] --> W[Stock catalog and qualification checks]
  H[Authorized Admin or CLI] --> P[Exact enrolled plan]
  W --> P
  P --> S[Versioned stage and selection]
  S --> J[Existing generation and governance transaction]
  J --> R[Next Worker startup]
  W --> R
  R --> G[Running provider registry]
```

## Subscription request limits

Installation administrators use the provider configuration panel or
`confluxor platform provider-config input-limits` to read the effective
limits and source for each applicable subscription route. Read and write use
the installation provider configuration authority. To set a specific route,
run `confluxor platform provider-config input-limits set OP REV PROVIDER WORDS BYTES`,
using the current numeric revision and a new operation UUID. The request uses
`POST /api/v1/platform/provider-configuration/input-limits`, with `version: 1`,
`operation`, `expectedRevision`, `provider`, `maximumWords` and
`maximumSerializedBytes`. A conflicting revision requires a fresh read.
Use the same operation and exact inputs for an authorized replay after an
uncertain reply.

Workspace administrators with delegated provider management authority can
view installation ceilings, effective values and their source with
`confluxor workspace providers` or the workspace provider panel. To update just
the subscription limits, run:

```text
confluxor workspace provider-input-limits OP REV INSTALLATION_SHA256 EFFECTIVE_PROVIDERS_CSV_OR_DASH [PROVIDER WORDS BYTES]...
```

Copy the current workspace revision and installation revision from the
scoped read. Supply the full effective provider set as comma-separated
references or `-` for an empty set. Supply every override to retain as a
provider, words and bytes triplet. Omit all triplets to clear the overrides.
This sends `preserveProviderEligibility: true` and the complete
`subscriptionInputLimitOverrides` array to the existing workspace eligibility
endpoint. The existing explicit or inherited allowlist stays in effect. The
server rejects overrides above the installation ceilings and checks current
authorization and both revisions.

The two limits apply to the assembled subscription request before transmission.
Defaults are 2,000 words and 16,384 UTF-8 bytes of serialized JSON. Each configured
limit accepts 1 through 65,536. These are local checks. Provider-reported token
usage arrives after inference when supported. The controls do not grant provider
entitlement or authorize inference. [Exact counting and sender boundary](../../adr/0050-provider-control-boundary-for-bounded-live-inference.md)

## Verification

The focused stock .NET fixture uses the published route implementation via loopback Kestrel, the CLI and actual provider registry composition with synthetic storage. It covers signed model evidence, route qualification drift at both mutation entry points, exact replay, unauthorized actions, selection CAS and a complete pre-restart, populated-registry and rollback sequence without inference. Local verification passed 17 focused stock checks and 26 existing engineering lifecycle checks. The native installed Worker and PostgreSQL fixture independently checks the durable event rows after the same sequence with synthetic signed evidence. It was enumerated without startup because native prerequisites remain blocked.

Six focused portal tests cover ownership, grants, bounded metadata, exact selection, rollback destination, and retry after a lost delivery. The full portal run passed all 723 exact cases. The provider module reached 98.80% line and 97.47% branch coverage. Native installed browser and exact-candidate evidence remain pending. [Acceptance mapping](acceptance.json)
