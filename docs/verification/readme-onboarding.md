# README and onboarding verification

This update documents the accepted Milestone A test checkpoint. It adds an offline bootstrap profile, a local dependency check mode and offline diagnostics. It uses the existing PostgreSQL provisioning and acceptance entry points. [Installation](../installation.md) · [Milestone A final acceptance](milestone-a-final.md)

## Fresh offline evidence

| Command or check | Result |
| --- | --- |
| `bash scripts/verify-milestone-offline.sh` | Exit 0. Nine projects built, zero warnings and errors. The audited build and .NET test commands exited 0. |
| Offline suites | 231 application, 87 persistence and 74 PostgreSQL script tests passed. Zero failed or skipped. |
| Immutable migration checksums | Both expected source SHA-256 checksums matched. |
| `bash scripts/doctor.sh --offline` | Exit 0. Invalid argument returned exit 2. |
| `dotnet run --project tools/CodexSmokeTest --no-build --` | Exit 0. Help listed `health`, `discover` and `execute`. |
| DatabaseMigrator parser smoke | All four documented subcommands reached expected credential rejection with empty redirected stdin. Each returned exit 3 before database access. The offline persistence suite also exercised CLI contracts with synthetic delegates. |
| Worker startup | The default launch produced no heartbeat in the sandbox and exited 130 after SIGINT. With `DOTNET_hostBuilder__reloadConfigOnChange=false` and `--no-launch-profile`, the worker emitted seven heartbeats and exited 0 after SIGINT. [Troubleshooting](../troubleshooting.md#worker-startup) |
| Shell syntax, repository links and Markdown | All 13 shell files and 20 documented Bash blocks passed syntax checks. All 261 relative documentation link occurrences and 50 shell script references resolved. Markdown and Git whitespace checks passed. |
| Mermaid | Five diagrams passed local structural checks. A Mermaid parser or renderer was unavailable locally. |

## Scope

The bootstrap and package installs were left unexecuted. No database connection, Keychain access, migration execution, live inference, cloud resource provisioning, host configuration change or external spending took place. Clean-cluster provisioning and the documented test credential pipe remain live-unverified. The recorded final Milestone A result is historical live evidence for an existing configured reference environment.
