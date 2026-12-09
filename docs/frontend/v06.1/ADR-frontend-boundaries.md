# V06.1 decision · One optional portal with Admin and User modes

**Status** Owner-approved frontend direction. Workspace frontend implementation and deterministic checks are in this branch. Installation authority, native verification and exact backend integration are open.

Deliver one build, one navigation shell, one public-client sign-in flow, one scoped API client and one component system. Admin groups administrative features with explicit workspace or installation scope. User groups the person's engineering, financial and observability data. The URL selects a view. The Worker decides whether canonical identity and current resource grants allow each read or effect.

Switching mode or workspace remounts the data boundary, cancels the old requests and revalidates before showing protected data. A workspace administrator also needs the existing scoped management read to enter Admin. Application authority remains distinct from provider claims, OAuth grant shape, and eligibility to perform an operation. Neither path restores approval consent, administrative drafts or previously cached data from another mode.

Keep existing machine credentials in their protected API and service paths. The installation queue panel uses the human queue grant for bounded local counts and leaves machine diagnostics behind the existing service boundary. [Queue authority](installation-queue.md) Retain the existing installation rendering modules and API predicates. The browser requires a canonical installation grant and server-controlled operation scope before those modules can be enabled. The installation trust read uses its own human grant and distinguishes effective policy, admitted request evidence and optional process counters. [Trust authority](installation-trust.md) Separate recent owner authentication for eligible exceptions remains mandatory. [Backend contracts](backend-contracts.md)

Provider and model management selects exact operator-enrolled generations through the common Worker ledger. Admin and CLI share purpose-specific grants and separate action authority. [Provider configuration](provider-configuration.md)

An installation may have one personal workspace and one principal. Team membership and additional workspaces are optional. Document the baseline handoff link and require idempotent owner bootstrap and a filtered workspace directory in the final backend. The same validated configuration lifecycle applies to all clients. The optional assets run without a frontend server, and disabling them leaves the authoritative Worker and CLI available.

Use local CSS, native SVG and semantic tables for bounded graphs and dashboards. ADR 0016 and ADR 0039 govern provider independence and telemetry topology. There are no new package dependencies, product prerequisites, cloud calls or changes to the native subscription-first reference workflow.
