# Confluxor technical documentation

Documentation covers current product contracts, milestone plans, operator
procedures and historical verification. A feature description or configuration
example is not proof that a target is supported. Use the linked milestone
evidence for each implementation and acceptance claim. Historical records keep
their original revision and result.

## Start here

- [Current source, development and release status](current-status.md)
- [Offline configuration check](../README.md#start-here)
- [Developer installation and verification](installation.md)
- [Configuration reference](configuration.md)
- [Current V1 acceptance gates](verification/v03-live-acceptance-register.md)
- [Milestone sequence](../milestones/00-index.md)

## Product contracts

| Topic | Reference |
| --- | --- |
| Architecture and boundaries | [Overview](architecture/overview.md), [current Build lifecycle](architecture/build-lifecycle-current.md), [diagrams](architecture/diagrams.md), [decisions](adr/) |
| Providers and execution modes | [Provider architecture](architecture/providers.md), [Codex](providers/codex.md), [execution modes](adr/0010-execution-modes.md) |
| Deployment and platform choices | [Default profile](deployment/default-profile.md), [portability](architecture/platform-portability.md), [portable hosting](deployment/portable-hosting.md) |
| Persistence and recovery | [Database security](architecture/database-security.md), [portable PostgreSQL](deployment/portable-postgresql.md), [recovery](deployment/recovery.md) |
| Security and governance | [Security policy](../SECURITY.md), [protected tests and workflow controls](governance.md), [operating rules](operating-rules.md) |
| Support and troubleshooting | [Troubleshooting](troubleshooting.md), [security reporting process](../SECURITY.md#reporting-a-vulnerability) |
| Licensing and attribution | [Confluxor Public License 1.1](../LICENSE), [base terms](legal/LICENSE-BASE.txt), [licensing FAQ](legal/LICENSING-FAQ.md), [NOTICE](../NOTICE), [COPYRIGHT](legal/COPYRIGHT), [third-party notices](../THIRD-PARTY-NOTICES.md) |
| Contributor agreements | [ICLA and CCLA, privacy and verification](legal/README.md) |

## Implementation and evidence

The [implementation history](implementation/) and [verification records](verification/)
retain versioned scope, commands and outcomes. Use the [V1 acceptance register](verification/v03-live-acceptance-register.md)
to distinguish local implementation from native provider, hosted deployment,
and public-release gates. The [V10 README inventory](audit/v10-readme-dispositions.md)
records the disposition of every tracked README. The separate
[repository file inventory](audit/v10-repository-inventory.csv) records every
tracked baseline path and each current non-ignored candidate path, with file
class, surface class, source identity and a retention/correction disposition.
Those inventory labels do not approve public disclosure or replace semantic
review of the source, artifacts, licensing or supply chain.

## Future product work

The [team-platform specification](team-platform/spec.md) and the
[product roadmap](../ROADMAP.md) describe prospective scope. Treat those
capabilities as planned until their exact acceptance evidence is recorded.

[V1 release notes draft](release-notes-v1.md) records the locally accepted scope, one live draft-PR journey and pending release evidence. The [regenerated PDF manuals](../manual/README.md) provide current pre-release technical and contributor guidance with editable sources. Live source and acceptance records remain authoritative.
