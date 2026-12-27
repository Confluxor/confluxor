# Contributing

The active [private V1 development profile](docs/development/private-v1.md) grants
standing routine engineering and private integration authority. Follow its retained
safety boundaries and mandatory strict-governance restoration gate before release.

Read [AGENTS.md](AGENTS.md), the [canonical context](docs/project-context.md), the [architecture](docs/architecture/overview.md), and the relevant phase and ADR before making changes. Use a stable .NET 10.0 SDK and keep provider-specific and platform-specific behaviour behind the contracts in [Confluxor.Core](src/Confluxor.Core/ProviderContracts.cs).

The project uses the Apache License, Version 2.0. Contributions are accepted only under a signed Confluxor Contributor License Agreement: the [ICLA](docs/legal/cla/ICLA.md) for each person, and the [CCLA](docs/legal/cla/CCLA.md) or an accepted written authorisation where an organisation has rights in the work. The [privacy notice](docs/legal/cla/PRIVACY-NOTICE.md) explains how personal data is used. These texts are in legal review. Do not sign them until they are marked final.

Contributions are not submitted under the Apache License 2.0. This text is an explicit statement for Section 5 of that licence. Valid licences that were given earlier stay in force. Separate agreements with the licensor retain their terms.

Submit material you have authority to contribute. Mark third-party material clearly, name its source and licence, and preserve applicable third-party licence and notice text. Name every AI tool that you used in the pull request description, on one line that starts with `AI-Use:`. Write `AI-Use: none` if you used none. Review direct and transitive dependency attribution whenever the resolved dependency graph changes. [Licence, including Sections 1 and 5](LICENSE) · [NOTICE](NOTICE) · [Copyright](COPYRIGHT) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Run a focused check for the code you change, then run the full offline suite:

```bash
dotnet test tests/Confluxor.Providers.Codex.Tests/Confluxor.Providers.Codex.Tests.csproj --disable-build-servers -m:1 -p:UseSharedCompilation=false
bash scripts/verify-milestone-offline.sh
```

The test project runs an executable harness. Look for the named passes, a nonzero test count and the command exit status. Add synthetic fixtures and fake subprocesses where needed. Keep live inference and account responses out of default tests.

Keep the README and diagrams current under [AGENTS.md](AGENTS.md). Update the implementation record, architecture, ADRs where decisions change, changelog, roadmap, troubleshooting and verification evidence for each implementation phase. Record the commands used and distinguish offline checks from live observations. Review every Git candidate for private data before staging and follow the [security guidance](SECURITY.md).
