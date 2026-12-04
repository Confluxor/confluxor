# ADR 0023 · Local management host

**Status** Private proposal, unverified.

Use an explicit worker mode with the .NET 10 ASP.NET Core shared framework.
Keep the listener on literal IPv4 loopback and require operator-provisioned
TLS material. Kestrel and platform TLS supply cryptography. The minimum is
configurable between TLS 1.2 and 1.3 with no plaintext fallback. Bearer
credentials are independent read and submit capabilities. The trusted
supervisor selects environment or redirected stdin injection at startup.
Rotation uses restart. No application-owned signature format is introduced.
Remote transport, signed requests, PKI policy and post-quantum capability
evidence remain open.

Keep capability grants in the host, outside Core. The first operational task
is a replay-safe queue check with local bounded persistence. This keeps
restart behavior reviewable while the trusted work catalogue and resolver
needed to submit real work to the existing B coordinator remain open.
[ADR 0021](0021-atomic-accounting-and-durable-scheduling.md) retains authority
over provider dispatch and settlement. Management restart policies belong
to the operator's supervisor. Provider subscriptions, native reference
onboarding and database credential selection retain their existing entry
points. I owns integrated observability.
