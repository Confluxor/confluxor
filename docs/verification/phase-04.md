# Phase 4 · Verification

## Historical result

The solution built five `net10.0` projects with zero compiler warnings and errors. The offline harness reported 24 passing tests using fake subprocesses and synthetic fixtures. The historical environment blocked MSBuild worker sockets and restricted NuGet access. Single-node builds with build servers disabled worked.

## Reproduce

From the checkout root with the SDK selected by [global.json](../../global.json):

```bash
dotnet build EngineeringOrchestrator.slnx --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet test EngineeringOrchestrator.slnx --no-build --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
```

Inspect both exit statuses and the harness output. The Phase 5 wrapper runs those commands and confirms execution:

```bash
bash scripts/verify.sh
```

The suite covers transport correlation, error handling and process lifecycle; model pagination and hiding; quota parsing and sparse updates; and execution authentication gating, sandbox arguments, telemetry, failure handling, cancellation and timeout. Previous live evidence covers the [CLI](../implementation/02-authentication.md) and [discovery probe](../implementation/03-discovery.md). Live production-adapter inference and durable job scheduling remain unverified.
