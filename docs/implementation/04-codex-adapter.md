# Phase 4 · Codex adapter

Historical Phase 4 checkpoint. Later direct execution evidence and the current
coordinated denial are recorded in the [Codex guide](../providers/codex.md);
the [canonical context](../project-context.md) governs current status.

Implemented provider-neutral Core contracts and the [Codex adapter](../providers/codex.md). The app-server client handles the handshake, asynchronous RPC correlation and discovery. It paginates the live model catalogue, filters hidden models, merges sparse quota notifications and preserves exact credit balance text. The execution path uses the subscription-authenticated CLI, restricts its sandbox and service tier, parses JSONL token telemetry and classifies failures, cancellation and timeouts.

Offline tests use a fake Codex subprocess and synthetic fixtures. Restricted NuGet access motivated an executable test harness without xUnit or a separate test-framework package. Existing application dependencies still use NuGet. Migration to a standard xUnit runner remains a future improvement. Single-node MSBuild with build servers disabled resolved sandbox worker-socket failures.

[Phase 4 verification](../verification/phase-04.md) records the historical results and how to reproduce them. The production adapter has yet to run a live inference smoke test. The Worker remains a heartbeat scaffold.
