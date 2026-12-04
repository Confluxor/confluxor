# Milestone T04 · Engineering workflows

Integrated in [PR #3](https://github.com/mmeshref/orchestrix/pull/3), merge
`a79cf54fadeba79cf8c22d04e87bd07a67970c72`. The PR records scoped verification on
`22f2de0f48c2a45a2bbf491ccf7fd568981d48b5`: Release workflows, PostgreSQL queued-job
restart recovery on both lineages, macOS Docker containment and cancellation/crash
container removal. These are historical recorded results, not freshly rerun here.
The T05 serialization repair subsequently ran the offline workflow suite successfully.
Linux Docker containment, internal partially executed Build-step recovery, live provider
inference and deployment-plan composition remain unverified or unimplemented as below.

## Existing contracts and extensions

| Existing boundary | T04 draft |
| --- | --- |
| T01 `ManagementIdentity` and T02 `ResolveBacklogAuthority` | The same management host can expose authenticated submit, continue and candidate routes. The API supplies the linked principal. The service resolves the imported task and current ownership. |
| CORE `StepInputGate` and durable clarification | A versioned named step defines evidence and owner decisions at enqueue, resume, dispatch and retry. A policy digest binds the action and its limits to the run. Existing question operations retain authority and answer provenance. Mode selection applies to a new run and an existing run ID rejects a changed mode. |
| B `DurableScheduling` and T03 allowances | Lease admission reserves the authenticated requester's allowance against an engine-supplied quote. The engine handles missing estimates and capacity before acquisition. The store records the accepted candidate reference in the same transaction that terminally settles the local check lease. |
| C provider registry, D attributed snapshot context, F `EvidenceRouter` and the coordinator | Engine-owned plans supply scoped D evidence and the exact F comparison. Continuation re-evaluates F and uses `ScheduledExecution`. Analyze accepts scoped findings, breakdown, reproduction, acceptance criteria, risks and an automation comparison. Assist requires a stored answer and accepts a next-action suggestion and risks. Model text carries no action authority. |
| E managed snapshot worker | E provides scoped text reads and fixed synthetic work. Build needs a disposable writable tree and independent preventive controls. The server selects the Docker adapter through a backend-neutral contract. |

The draft adds opt-in mapping to the existing management host. The bodyless
submit route is `POST /api/v1/workspaces/{workspace}/backlog/{task}/runs/{run}?mode=Analyze`
with the user scope `workflow:run`. The same run path supports
`POST …/continue`, `POST …/cancel` and `GET …/candidate`. CORE's existing question routes
handle answers. A body, client-supplied policy, requester override or
continuation for another principal is refused. Review responses are scoped
to the current requester and task revision.

The standalone `manage` entry point still needs a trusted composition
that supplies the immutable plan catalog, D-backed scope resolution,
reviewed F comparisons and authoritative quote source. The server
composition entry point accepts these dependencies. T04 adds no pilot
model settings. CORE continues to deny monetary dispatch.

## Docker Build

The trusted launcher sends a bounded regular-file tree on stdin from
engine-materialized inputs. It selects an exact digest, local Docker
endpoint and named, operator-configured check commands. Revision pins,
file bytes, checks and timeout are bound to the admitted run. The v1 input
format carries file bytes and paths. Symlinks, executable metadata and
arbitrary mounts require a separate supported contract.

Checks run as a non-root user with a read-only root, a bounded writable
workspace, no workload networking, no inherited launcher environment,
no workload Docker socket, dropped capabilities and no new privileges.
The launcher uses a digest already present on the approved daemon and
rejects images with declared volumes. Both output streams are discarded
with byte limits and Docker logging disabled. The engine bounds the
check duration and asks the daemon to remove interrupted containers.
Exit codes from the trusted launcher are evidence about the named check.
A workload's claims cannot establish isolation or test success.

The engine checks its lease, authority, credit reservation, prerequisite
coverage and current pins before execution and between checks. It repeats
the fence before accepting a candidate. Unacknowledged or interrupted
attempts can recover under B after lease expiry and rebuild the same pinned
tree. Every check gets a fresh tree. Failed and incomplete checks are
visible in the bundle and bar its required-check predicate. CORE publication
preflight refuses T04 runs. Candidate
metadata is staged under its content hash in a private engine directory.
The settlement reference exposes accepted metadata. Unreferenced files
can remain after interruption. Verify candidate-dir durability, daemon
cleanup after launcher failure and atomicity across an operator's chosen
revision source and scheduler before enabling Build. Build checks are
local-only and execute an already materialized candidate. Provider-assisted
candidate generation and a concrete deployment plan source are open.

## Bedrock Converse

The server inference boundary contains the only concrete Bedrock runtime
adapter in this draft. An injected transport receives a non-streaming,
tool-free single-turn request at the exact configured commercial region
and model ID. Input bytes, requested and reported output tokens, response
bytes and time are bounded. Error bodies never enter results. Cost remains
unknown. The offline fixture uses an invented model identifier and observes
only the wire contract. Live engine-owned signing, entitlement, pricing and
recipient enforcement require separate evidence. [Converse API](https://docs.aws.amazon.com/bedrock/latest/APIReference/API_runtime_Converse.html)

## Integration verification

1. Review the exact draft against protected-file requirements and run
   `dotnet run --project tests/Orchestrix.Workflows.Tests` during authorised
   offline integration. This executable uses synthetic transport, scheduler
   persistence, provider and Build backend fixtures by default.
2. Run the same containment fixture once on each approved macOS and Linux
   Docker target. Supply an absolute Docker CLI path, local Unix socket
   path, isolated CLI config directory and locally present digest-pinned
   test image with `/bin/sh`, GNU tar and timeout, and basic coreutils.
   Confirm the image has no declared volumes or host-specific credentials.

   ```sh
   dotnet run --project tests/Orchestrix.Workflows.Tests -- \
     --docker-containment "$DOCKER_CLI" "$DOCKER_SOCKET" "$DOCKER_CONFIG_DIR" "$PINNED_TEST_IMAGE"
   ```

3. Independently inspect daemon-side options under each host runtime.
   Corroborate namespace isolation, hard resource limits, no host bind mounts,
   no socket or credential inheritance and no route to instance metadata or
   credential services. Use synthetic markers and route inspection without
   contacting EC2 metadata. Check forced launcher interruption, cleanup and
   restart from an expired lease. Record the exact runtime, architecture and
   image digest. A fixture run alone does not approve containment.
4. Verify the management routes with T01 credentials issued for a synthetic
   tenant and confirm PostgreSQL accepts the existing schema and transaction
   flow. Run applicable offline regression and profile-aware integrity checks under the
   standing private V1 authorization, recording actual counts and exit codes.

The Docker fixture covers allowed workspace writes and denied access outside
the workspace, credential paths and egress. The PR #3 record covers the named macOS runtime; Linux remains pending.
The subscription-first native macOS reference remains unchanged. Docker is
the configurable first Build backend and Bedrock lives behind its server
adapter. Core dependency verification passes; wider target-specific acceptance remains pending.
