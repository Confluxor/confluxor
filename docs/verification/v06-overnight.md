# V06 overnight implementation and local verification

The exact starting candidate was `e5cab044abbfc0c52232adbcdf1d39b8c873fbd1`.
The corrected delivery preserves the adopted 15 post-images, migration
19/1019 histories and the original protected test failures. All three
corrected patch proposals remain outside the candidate.

## Exact approval diagnosis

The protected T05 fixture currently fails at its inherited migration suffix
assertion. The proposed suffix preserves the original exact sequence
predicate and checks migrations 19 and 1019. The first prior preflight
reached a Git manifest failure and a private scratch rerun stalled. An
instrumented copy in private scratch showed the APIs were never mapped:
the stall was in the fixture's default ASP.NET host builder. Turning off
config reload in a diagnostic released that stall. The production
`ManagementHost` already uses an empty builder and controls its config
sources. The unchanged exact proposed fixture, compiled as an external
build input, passed one scenario using the existing verifier's
`DOTNET_USE_POLLING_FILE_WATCHER=1` and private canonical `TMPDIR`. It
exercised the original Git manifest, current reviewer, conflicting and
expired review, concurrent replay and receipt/disclosure properties.
This pass is a non-adopted proposal preflight. [ASP.NET host configuration](https://learn.microsoft.com/aspnet/core/fundamentals/host/generic-host)

## Deterministic scope

- Release `dotnet build Orchestrix.slnx -c Release -m:1 -nr:false
  -p:NuGetAudit=true -p:NuGetAuditMode=all` uses a private NuGet HTTP cache.
  Reports distinguish warm restore, advisory acquisition and compile results.
- `dotnet run -c Release --project tests/independent/governance/effect-recheck/EffectRecheck.csproj`
  exercises four positive and denied cases through Core scheduling and the
  reporting service with a synthetic storage collaborator.
- The registered reporting server regression covers 67 server assertions
  and 19 aggregate assertions separately. The owner guardrail fixture
  covers four groups in its signed synthetic identity and audit scope.
- POSIX CMS fixture execution uses explicit unittest discovery. Direct
  invocation of the Python module enters zero cases. The discovery run
  entered three and passed three.
- The OpenSSL same-session and libcurl prerequest designs each passed four
  synthetic cases. Source/build inputs and supported transfer profile are
  recorded in [ADR 0046](../adr/0046-connection-owned-hybrid-transport.md).

Native PostgreSQL 17 disposable initialization exited 1 on denied System V
shared memory. That blocks installed PostgreSQL migration, role, journal
and two publication acknowledgement scenarios here. The unchanged PGlite
results and corrected synthetic proxy cases have their prior reduced scope.
No installed Windows, rootless Docker, launchd or performance verdict is
conferred by the available evidence. Use the revision-bound delivery for
per-suite commands, raw counts, failures and platform prerequisites.

No provider-specific dependency or configuration default changed. Windows
CMS uses the existing optional NTFS and OpenSSL adapters. The synthetic
libcurl fixture has no product dependency. Core stays on its existing
portable contract and the subscription-first reference behavior is
preserved. The exact checks remain subject to independent acceptance.
