# 29. Server-owned engineering workflow execution

Status: owner decision adopted in the unverified T04 draft

Use the existing management API, scheduler, context, provider registry,
evidence router and coordinator. Bind the versioned step and immutable
work reference to the current task revision, authenticated requester,
CORE decisions and B lease. The requester funds admitted work from their
T03 allowance using an engine-owned quote. Unknown cost cannot authorize
dispatch.

Docker is the first, default-when-configured Build backend. Choose the
backend in the engine, independently of engine hosting, portal hosting and
inference provider selection. Mac mini and Linux EC2 use their local
Docker runtime. Missing or unapproved containment refuses the job.
There is no host shell fallback. Concrete Docker and Bedrock dependencies
stay outside Core.

The trusted launcher alone controls Docker. It creates a bounded, isolated
workspace from exact revision pins. Workloads have no inference or publishing
authority, credential inheritance, Docker socket, host checkout or outbound
network. Treat Docker and image configuration as part of the trusted
boundary and require evidence separately on each target before activation.
The engine owns lease fencing, durable review evidence and provider calls.

The draft supports local checks over a pre-materialized candidate. Model
calls use the coordinator and existing routing and funding gates. This ADR
does not authorize any paid invocation, publication, or pilot deployment.

The V05 optional Docker adapter places its image timeout around the entire shell
bootstrap, including candidate archive ingestion. The image must already contain
the qualified timer, shell, tar and configured check executables. The host timeout
also bounds its client. Interrupted cleanup can request removal only by a full
container ID acknowledged through the launcher's private per-attempt file.
A missing or malformed ID leaves removal to the image deadline and daemon
automatic removal. After a worker or daemon crash, the operator must verify
the runtime completed cleanup. Linux container PID 1 behavior, the qualified
image binaries, daemon restart and target cleanup still require a daemon-backed
acceptance run. The synthetic launcher exercises the host contract locally.

## Windows stock catalog in V06

Use private fixed NTFS roots and fresh isolated Git metadata for trusted Git operations. Verify directory ancestry and file ACL/link identity at the Worker boundary. Stage content-addressed artifacts through the same scheduler and approval contract. The Windows stock verifier executes the existing bounded declarative source checks. An executable Windows workload requires a preventive isolation backend and independent runtime evidence before selection. Native SCM and launchd stop use the existing process-lifetime fences for admission, dispatch and publication.

## V09 local-first clarification

The personal OS-account-backed client and explicitly authenticated managed clients use the same admission, scheduling and delivery pipeline. Identity supplies a principal and leaves exact authority, verification and publication unchanged. [ADR 0049](0049-local-first-personal-identity-and-on-demand-privilege-elevation.md)
