# Foundation update verification

The operator selected Apache-2.0 and accepted the hardware-independent architecture. This update covers licensing, attribution, package metadata and documentation. [Portability ADR](../adr/0015-hardware-and-platform-independence.md) · [Milestone P scope](../../ROADMAP.md#milestone-p--platform-and-provider-independence)

## Offline results

Reference environment was native Apple Silicon macOS with .NET SDK 10.0.404. The repository verifier kept NuGet auditing enabled.

| Command or check | Result |
| --- | --- |
| `bash scripts/verify-milestone-offline.sh` | Exit 0. Solution build exit 0, with nine projects and zero compiler warnings or errors. The .NET test command exited 0. |
| Application, persistence and Python fixture harnesses | 231, 87 and 74 tests passed respectively. Total 392 passed, zero failed and zero skipped. |
| `bash scripts/bootstrap.sh --offline --check` and `bash scripts/doctor.sh --offline` | Both exit 0. |
| `dotnet run --project tools/CodexSmokeTest --no-build --` | Exit 0 with usage output. |
| Reference worker startup with `DOTNET_hostBuilder__reloadConfigOnChange=false` | CLI exit 0 after SIGINT. Heartbeat and graceful shutdown observed. Default configuration reload reproduced the documented sandbox startup stall. [Worker troubleshooting](../troubleshooting.md#worker-startup) |
| MSBuild property evaluation | All nine solution projects evaluate to `PackageLicenseExpression=Apache-2.0`. Separate checks retained a supplied expression, file and legacy URL. |
| License and migration integrity | Operator-supplied LICENSE and both SQL migrations matched their original SHA-256 digests. Git attributes preserve LICENSE bytes across checkouts. |
| Resolved NuGet graph | Checked all nine restored graphs and local package metadata. 31 distinct ID/version pairs, 29 package IDs and three direct references. [Inventory and open redistribution obligations](../../THIRD-PARTY-NOTICES.md) |
| README and detailed architecture diagrams | The 762-line README has 14 complete inline Mermaid blocks. The detailed diagrams have eight. All 22 passed local Mermaid grammar parsing. The syntax-only Node harness supplied a label-sanitisation shim because it had no browser DOM. |
| Documentation and change review | Checked 465 relative links and heading anchors across 75 Markdown files, repository paths, current versus planned commands, licensing and support statements, candidate content for sensitive values, and tracked, staged and new-file whitespace. |

The build emitted a macOS security-framework diagnostic outside the compiler warning and error counts. No operator credential workflow was run.

| File | SHA-256 |
| --- | --- |
| `LICENSE` | `cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30` |
| `1__initial_schemas.sql` | `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8` |
| `2__execution_persistence.sql` | `6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021` |

## Existing live evidence and follow-up

The recorded Milestone A evidence still covers 48 live security assertions and 11 live persistence verification groups in the reference test environment. Production remains unmigrated. This update used no live inference, PostgreSQL connections, operator Keychain lookups, external spending or host installs. Cross-platform installation and acceptance belong to Milestone P. Artifact-specific notice and redistribution review remains open before public release. [Milestone A final evidence](milestone-a-final.md) · [Platform support and evidence](../architecture/platform-portability.md#target-support-and-evidence)
