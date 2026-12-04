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
