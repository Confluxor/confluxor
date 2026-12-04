# ADR 0022 · Explicit loopback chat inference

**Status** Draft in Milestone C. Execution and review are deferred.

Use a separate .NET adapter for the local, non-streaming OpenAI-compatible Chat
Completions subset. The host owns configuration and registration. Core owns
policy, admission, result acceptance and accounting. An operator can select a
provider ID and model explicitly. The existing registry owns the client
lifetime. B's durable path uses the same registered adapter after acknowledged
admission and intent.

Pin the TCP destination to the validated literal loopback IP and port. Use HTTP
for this explicitly selected transport, with proxy, redirects, cookies and
trace propagation disabled. The adapter makes no application-level retries.
Loopback constrains the network destination but provides no cryptographic peer
identity, confidentiality, integrity or post-quantum guarantees. It requires a
trusted local host or network namespace. Deployments requiring authenticated or
encrypted transport cannot use this adapter; no downgrade from HTTPS is
attempted. Any future remote transport must use verified TLS and separately
reviewed authentication and cryptographic capabilities under ADR 0020.

Enable the adapter only after the operator confirms that the listener is the
intended local runtime, enforces tool-free inference, prevents onward disclosure
and external side effects, and has no billing or credit-consuming upstream.
That confirmation records an operator's deployment finding. Neither loopback,
the request schema nor the health response establishes server containment.
Unconfirmed deployments, including generic loopback reverse proxies to cloud
services, lack the required authority. Per-task policy checks still apply.

Use reported inclusive input and output token counts where valid. Preserve
missing or unusable totals as unknown. Keep cached and reasoning counts as
breakdowns, and claims about capacity, quota or currency separate from tokens.
No API credential, package dependency or hardware restriction is introduced.
