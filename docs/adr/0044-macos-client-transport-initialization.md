# ADR 0044 · macOS client transport initialization

**Status** Implemented in V06. The published CLI and management readiness client have scoped synthetic peer evidence. PostgreSQL, installed provider and launchd qualification remains scoped to the receipts in the batch ledger.

## Decision

Use .NET 10 Network.framework for outbound TLS in macOS product processes. The Worker, engineer CLI and standalone migrator carry the same .NET host setting in their runtime configuration templates. The portable host and file-based database administration tool share the early AppContext opt-in in their composition root. The .NET runtime selects its own platform backend. Worker publishing, CLI packaging and launchd all consume the application's runtime configuration. Give direct adapter verification executables the documented process-scoped environment option when they exercise the same backend without a product host.

The setting is process-wide and must be set before the first network client initializes. It adds no dependency to Core, has no effect on Linux or Windows and introduces no native package, service credential or Keychain prerequisite for the client opt-in. Use maintained .NET 10 servicing versions supported on the deployed macOS version. The reference build uses SDK 10.0.404 and runtime 10.0.15. [.NET 10 TLS backend scope](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/libraries#tls-13-for-macos-client)

Database and qualified HTTPS routes retain their selected TLS floors and peer verification. The portable database profile can select a public trust root and TLS policy per purpose through the existing connection validator. Strict hybrid policies retain their fail-closed behavior. Incoming macOS TLS capabilities remain those of the server runtime or qualified ingress.

Native HTTPS verification exercises cancellation, truncated bodies, certificate rejection and a fresh connection after interruption. On macOS, the bounded gateway and funding instrument clients let the request-scoped handler close the connection on disposal. The route's one-connection enforcement remains in effect. On .NET 10.0.15 a raw TCP EOF can cancel pending Network.framework receive work. The qualified gateway keeps the receive pump active until TLS or HTTP establishes response completion or the request deadline cancels the invocation. An unframed successful response requires a valid TLS closure alert. Explicitly framed bodies must arrive in full. [Managed and owner-native evidence](../verification/v06-batch1-native-regressions.md) An early close from a remote peer can still leave the dispatch outcome uncertain. Reconcile that outcome through the existing persisted receipt boundary. Confirm deployed peers use correctly framed responses and use ASCII or A-label hostnames where the native backend requires them.

The V08 guarded work-source adapter uses this pending-record receive rule
after pinned TLS. Each physical request write retains its durable authority
fence, and the receive rule cannot start another request. Immediate-response
and truncated-body fixture checks passed at the corrected V08 worktree;
installed AT05 acceptance remains open.

## V09 compatible work-source composition

Network.framework remains the default. A macOS Worker with compatible work
sources may select the alternate .NET platform backend explicitly, before
initializing TLS in the process. With Network.framework on .NET 10.0.15,
the V09 guarded GitHub read stalled before the SCM peer received a request
while its physical write awaited a verified PostgreSQL checkout. The same
production persistence and pinned source adapter completed with the alternate
backend. Both paths retain transport minimums, peer verification, exact
destination and the physical-write authority fence. The selection is
unsuitable for a deployment whose TLS requirements the alternate backend
cannot satisfy. Hybrid-required configuration refuses this selection.
