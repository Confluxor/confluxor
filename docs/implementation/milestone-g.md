# Milestone G · Local operations candidate

**Private draft.** All execution and acceptance evidence is deferred.
[Draft receipt](../verification/milestone-g.md) · [Draft ADR 0023](../adr/0023-local-management-host.md)

The worker has an explicit `manage` mode. The default invocation still starts
the heartbeat scaffold. Management serves a small browser dashboard and a
versioned API over HTTPS on IPv4 loopback. The only task type is a local queue
check. Its completion demonstrates that the worker picked up an admitted task
and persisted the transition. It has no provider, database, tool, or external
effects. Management integration for real work needs an operator-approved
immutable work catalogue and a trusted resolver for B scheduling. The API
does not accept task bodies, provider choices, approval flags, grants, secrets,
or paths.

| Route | Authority | Outcome |
| --- | --- | --- |
| `GET /` | Local browser | Dashboard shell. Type a read or submit credential for task requests. The token stays in page memory. |
| `GET /health/live` | Loopback | Empty 200 when the process answers. |
| `GET /health/ready` | Loopback | Empty 200 while accepting work, otherwise 503. |
| `PUT /api/v1/tasks/{uuid}` | Submit | Empty request. 202 for a persisted task, 200 on replay, 400 for an empty UUID or a body, 429 at capacity, 503 when admission is stopped. |
| `GET /api/v1/tasks/{uuid}` | Read or submit | 200 with UUID and current state, or 404 for an unknown UUID. |

Send the management credential in the Authorization header as a bearer token.
A missing or invalid credential returns 401. A read token used for submission
returns 403. Grants apply to the single local service instance. There are no
tenant, project or per-user roles. For an ambiguous submission, check the same
UUID or repeat the PUT with that UUID. Clear the dashboard Task ID field before
submitting a new check.

Submission polls serially for at most eight requests, including the PUT. Each
request has a three-second timeout and successive checks wait 1.5 seconds.
Standalone status and readiness checks are one request each. The worker uses
a configurable periodic timer and processes at most one item per tick.
Kestrel bounds connections, headers and request body size.

The queue holds a bounded, versioned snapshot of UUIDs and completion flags
in a dedicated local state directory. Submission and completion publish a
flushed replacement while holding one process lock and one in-process gate.
Startup loads and validates the snapshot before binding. Persistence failures
latch readiness off and block subsequent admission. A foreground supervisor
can signal normal shutdown. Admission and processing stop, pending tasks are
retained, and the same directory is required on restart. Completed IDs remain
in the snapshot for idempotency. There is no automatic pruning. Use a fresh
operator-provisioned state directory for a new service history once capacity
is exhausted. Failed or abruptly killed writes can leave an unpublished
temporary file. Crash and filesystem-specific durability, especially power-loss
durability of directory updates, require later acceptance.

Use a dedicated OS identity with an operator-controlled, local state directory
and trusted parent paths. State directory mode must be 0700. A single host
process owns the directory. Shared/network filesystem and multiple-replica
hosting are outside this design. Windows management state and TLS key security
are denied pending a suitable ACL adapter. Native macOS and Linux remain
unverified, as does any container configuration.

[Management configuration](../configuration.md#management-draft) ·
[Supervisor contract](../deployment/portable-hosting.md#management-candidate)
