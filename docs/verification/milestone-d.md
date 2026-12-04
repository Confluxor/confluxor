# Milestone D · Draft receipt

Private candidate. Build, regression, static verification suites, restore,
linters, probes and simulations that execute the code were deferred by the
operator. No build or test exit codes, compiler counts, test totals or
architecture-independence results exist for this candidate. No live inference,
external context transfer, service activation, spending or Git publication occurred.
Inherited C candidate results remain unverified.

## Offline acceptance to run after the deferral

1. Run `dotnet test tests/Orchestrix.Context.Tests/Orchestrix.Context.Tests.csproj -m:1`
   and capture the actual context pass/fail/skip counts and exit code. The
   synthetic cases cover explicit grants, case and path aliases, links, invalid
   and oversized files, stale/future sources, rank ties, byte/token/result limits,
   exact approved history and cancellation. Report Windows link skips and
   rerun that case on a host with link privileges for Windows acceptance.
2. Run `dotnet build Orchestrix.slnx -m:1` and
   `dotnet test Orchestrix.slnx -m:1`. Capture counts for every executable
   suite independently, including context. Then run the documented portable
   regression, architecture and integrity checks. Preserve existing baselines
   and record any inherited candidate failures separately.
3. Exercise the filesystem cases on the macOS reference, Linux and Windows
   native ARM64/x64, and Linux ARM64/x64 containers with controlled snapshots.
   Record the actual platform coverage and validate the deployment snapshot
   prerequisites. No provider, credential, network or live database checks
   are needed for the D synthetic suite.
4. Review the trust boundary with the eventual consumer before activating any
   prompt assembly. Representative context quality, token and latency comparisons
   remain open. AWS Context and MCP adapter acceptance is future work.

## Protected review at merge

The following exact candidate files need operator review under the repository
integrity procedure. No existing test body, fixture, migration, settings or
governance rule was changed.

| Protected path | Reason |
| --- | --- |
| `Orchestrix.slnx` | Register the local adapter and additive test project for normal build and regression discovery. |
| `src/Orchestrix.Context.LocalFiles/Orchestrix.Context.LocalFiles.csproj` | Keep filesystem code outside Core using the existing SDK and a Core-only reference. |
| `tests/Orchestrix.Context.Tests/Orchestrix.Context.Tests.csproj` | Run the isolated synthetic cases through the existing dependency-free regression pattern. |
| `tests/Orchestrix.Context.Tests/Program.cs` | Add synthetic acceptance cases without editing existing tests or fixtures. |

No protected change is approved for merge. Use the exact candidate diff at
merge review. See [implementation and limitations](../implementation/milestone-d.md).

## Candidate file inventory

- Context contracts in `src/Orchestrix.Core/ContextContracts.cs`.
- Local implementation in `src/Orchestrix.Context.LocalFiles/LocalContext.cs`,
  `src/Orchestrix.Context.LocalFiles/RepositorySnapshot.cs` and
  `src/Orchestrix.Context.LocalFiles/LocalReviewCatalog.cs`.
- Build and synthetic test inputs listed in the protected review table.
- Overview and onboarding in `README.md`, `ROADMAP.md`, `CHANGELOG.md`,
  `docs/README.md` and `docs/project-context.md`.
- Design and deployment in `docs/architecture/overview.md`,
  `docs/architecture/diagrams.md`, `docs/adr/0006-provider-independent-context.md`,
  `docs/adr/0009-context-orchestration.md`, `docs/configuration.md`,
  `docs/deployment/default-profile.md` and `docs/troubleshooting.md`.
- Phase details in `docs/implementation/milestone-d.md` and this receipt.
