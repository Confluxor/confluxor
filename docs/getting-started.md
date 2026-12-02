# Getting started

Use an existing checkout at any path. Phase 1 used `~/Documents/EngineeringOrchestrator` as a default. The Phase 5 scripts locate the repository relative to themselves.

For an Apple Silicon Mac, install or verify the baseline dependencies:

```bash
bash scripts/bootstrap.sh
```

Open a new Terminal tab, return to the checkout and run the offline verification:

```bash
dotnet --version
bash scripts/verify.sh
```

A successful verification prints a build exit status of `0`, the count of passing tests and an offline test exit status of `0`. The offline suite needs the SDK and available NuGet packages. It uses neither a Codex login nor a running database.

To check the full host baseline after setting up the CLI and local database service, run `bash scripts/doctor.sh`. See [installation](installation.md) for PATH setup and [configuration](configuration.md) for the authentication boundary.

The Worker emits a heartbeat. The [Codex provider](providers/codex.md) is a library and its production integration smoke test is [planned](../ROADMAP.md).
