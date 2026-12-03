# Third-party notices and NuGet dependency inventory

This inventory records the packages resolved for the nine projects in the [solution](EngineeringOrchestrator.slnx) after the foundation update. Its source is each project's restored `obj/project.assets.json` graph for `net10.0`, with licence expressions, copyright fields and packaged notice files checked against the matching local NuGet cache entries. It covers the framework-dependent restore on the macOS ARM64 reference host. Runtime-specific, self-contained and container release graphs require their own review.

Project-owned material uses Apache-2.0. Third-party material retains its upstream terms. The table provides evidence for attribution and release review. Artifact-specific obligations and legal review remain open. [Project licence](LICENSE) · [Project attribution](NOTICE) · [Copyright](COPYRIGHT)

## Restored package inventory

Each row is a resolved package ID and version. **D** marks a project-level direct package reference. **T** marks a dependency reached through a package or project reference. A dash means the package version is absent for that project. The 31 resolved ID/version pairs represent 29 unique package IDs and include three direct references.

| Key | Solution project | Direct | Transitive |
| --- | --- | ---: | ---: |
| Core | `Orchestrator.Core` | 0 | 0 |
| PG | `Orchestrator.Persistence.PostgreSql` | 1 | 2 |
| Codex | `Orchestrator.Providers.Codex` | 1 | 1 |
| Worker | `Orchestrator.Worker` | 1 | 27 |
| PG tests | `Orchestrator.Persistence.Tests` | 0 | 3 |
| Codex tests | `Orchestrator.Providers.Codex.Tests` | 0 | 2 |
| Probe | `CodexProbe` | 0 | 0 |
| Smoke | `CodexSmokeTest` | 0 | 2 |
| Migrator | `DatabaseMigrator` | 0 | 3 |

| Package | Version | Licence expression | Core | PG | Codex | Worker | PG tests | Codex tests | Probe | Smoke | Migrator |
| --- | --- | --- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Microsoft.Extensions.Configuration.Abstractions | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Configuration.Binder | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Configuration.CommandLine | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Configuration.EnvironmentVariables | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Configuration.FileExtensions | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Configuration.Json | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Configuration.UserSecrets | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Configuration | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.0 | `MIT` | — | T | — | — | T | — | — | — | T |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.15 | `MIT` | — | — | T | T | — | T | — | T | — |
| Microsoft.Extensions.DependencyInjection | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Diagnostics.Abstractions | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Diagnostics | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.FileProviders.Abstractions | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.FileProviders.Physical | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.FileSystemGlobbing | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Hosting.Abstractions | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Hosting | 10.0.15 | `MIT` | — | — | — | D | — | — | — | — | — |
| Microsoft.Extensions.Logging.Abstractions | 10.0.0 | `MIT` | — | T | — | — | T | — | — | — | T |
| Microsoft.Extensions.Logging.Abstractions | 10.0.15 | `MIT` | — | — | D | T | — | T | — | T | — |
| Microsoft.Extensions.Logging.Configuration | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Logging.Console | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Logging.Debug | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Logging.EventLog | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Logging.EventSource | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Logging | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Options.ConfigurationExtensions | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Options | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Microsoft.Extensions.Primitives | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |
| Npgsql | 10.0.4 | `PostgreSQL` | — | D | — | — | T | — | — | — | T |
| System.Diagnostics.EventLog | 10.0.15 | `MIT` | — | — | — | T | — | — | — | — | — |

## Upstream licence and attribution evidence

| Packages | Copyright field from local package metadata | Licence and file evidence |
| --- | --- | --- |
| Microsoft.Extensions packages and System.Diagnostics.EventLog (all versions above) | © Microsoft Corporation. All rights reserved. | The manifests declare `MIT`. All 30 versioned packages carry byte-identical `THIRD-PARTY-NOTICES.TXT`, a .NET Runtime notice collection identifying separately licensed third-party material. SHA-256 `6d15e10a101c6bfff2ab4429ed061bf76c456fc4b23ad6b03e0d0f8377148a21`. No separate licence file was listed in these packages. [MIT licence text](https://licenses.nuget.org/MIT) |
| Npgsql 10.0.4 | Copyright 2025 © The Npgsql Development Team | The manifest declares `PostgreSQL`. No separate licence or notice file was listed in the cached package. [PostgreSQL licence text linked by the package](https://licenses.nuget.org/PostgreSQL) |

## Redistribution scope and open obligations

- The source checkout references packages for restore. Framework-dependent executable builds can carry third-party assemblies. The reference build copied Microsoft assemblies into the worker and copied the relevant Microsoft assemblies and Npgsql into the corresponding CLIs and test outputs. A source checkout, NuGet package, app bundle and container image have different contents.
- Before distribution, inventory the actual artifact and preserve all applicable copyright notices and licence texts. Carry forward applicable portions of the packaged Microsoft notice collection and include the licence texts and copyright notices for distributed MIT and Npgsql components. Review whether additional upstream attribution or licence terms apply to embedded material, runtime assets or native dependencies. That artifact-to-notice mapping and any additional Npgsql attribution beyond the observed manifest are unresolved.
- The externally acquired .NET SDK and shared runtime, PostgreSQL server and client tools, Bash, Git, Python, Homebrew, Swift and Codex CLI are separate from the application NuGet graph. Keychain is an OS facility. Subscription and cloud providers and optional local runtimes are external integrations. If a future distribution bundles any of these components, including .NET runtime packs or a container base image, review and include the applicable licence and attribution material for the exact artifact.
