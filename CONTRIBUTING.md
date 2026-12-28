# Contributing

The primary repository is [Confluxor/confluxor](https://github.com/Confluxor/confluxor). It is public pre-release source, not a released product. Work on an issue-specific branch and submit a PR to the target agreed with the maintainer. Do not push directly to `main` or `dev`. Obtain independent review, satisfy the actual required CI checks and applicable CLA verification, and leave merging to the authorized maintainer. Do not bypass protected checks. The [former private V1 development profile](docs/development/private-v1.md) is historical authority, not public contributor permission. See [current status](docs/current-status.md) for the separate governance restoration and release gates.

Read [AGENTS.md](AGENTS.md), the [canonical context](docs/project-context.md), the [architecture](docs/architecture/overview.md), and the relevant phase and ADR before making changes. Use a stable .NET 10.0 SDK and keep provider-specific and platform-specific behaviour behind the contracts in [Confluxor.Core](src/Confluxor.Core/ProviderContracts.cs).

The project uses the [Confluxor Public License 1.1](LICENSE) (`LicenseRef-Confluxor-Public-1.1`), a source-available licence incorporating Apache License 2.0 with overriding eligibility and competitive-use conditions. The [incorporated base terms](docs/legal/LICENSE-BASE.txt) are not an independent licence for material covered by the new licence. Earlier valid grants and third-party terms remain in force.

New contributions to the official project are governed by the approved [Individual Contributor License Agreement](docs/legal/cla/ICLA.md) and, when another organisation holds rights, the [Corporate Contributor License Agreement](docs/legal/cla/CCLA.md) or an accepted written authorisation. Submission alone does not create an independent Apache-2.0 grant. See the [privacy notice](docs/legal/cla/PRIVACY-NOTICE.md), [contributor verification guidance](docs/legal/cla/CONTRIBUTOR-CLA-GUIDANCE.md) and [AI-use policy](docs/legal/cla/AI-USE.md). Every PR must declare `AI-Use:` and identify all relevant third-party material. Contributors may work and open PRs before signing. No external contribution may merge into main or dev until the applicable agreements, contributor identities, rights and exact PR head have been verified by the Owner. Follow the [signing procedure](docs/legal/cla/SIGNING-PROCEDURE.md). Compliant Claude and other AI tool use is permitted under the AI-use policy. The signed copies and register remain private. Preserve applicable third-party notices and review direct and transitive dependency attribution when the graph changes.

[Licensing FAQ](docs/legal/LICENSING-FAQ.md) · [NOTICE](NOTICE) · [Copyright](docs/legal/COPYRIGHT) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Run a focused check for the code you change, then run the full offline suite:

```bash
dotnet test tests/Confluxor.Providers.Codex.Tests/Confluxor.Providers.Codex.Tests.csproj --disable-build-servers -m:1 -p:UseSharedCompilation=false
bash scripts/verify-milestone-offline.sh
```

The test project runs an executable harness. Look for the named passes, a nonzero test count and the command exit status. Add synthetic fixtures and fake subprocesses where needed. Keep live inference and account responses out of default tests.

Keep the README and diagrams current under [AGENTS.md](AGENTS.md). Update the implementation record, architecture, ADRs where decisions change, changelog, roadmap, troubleshooting and verification evidence for each implementation phase. Record the commands used and distinguish offline checks from live observations. Review every Git candidate for private data before staging and follow the [security guidance](SECURITY.md).
