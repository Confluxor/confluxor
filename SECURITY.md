# Security

## Reporting a vulnerability

Contact a project maintainer privately through an established private channel. Include the affected revision, a concise reproduction using synthetic data, and the potential impact. Redact credentials, account and session identifiers, private paths, prompts, responses and balances. Keep reports containing sensitive material out of public issues and Git. A dedicated reporting address has yet to be established.

Maintainers track confirmed V1 assurance vulnerabilities under the [V12 finding tracking and remediation contract](milestones/milestone-v12-execution.md#4-v12-c---finding-register-severity-and-remediation). Keep findings in the approved restricted tracker until any separate disclosure approval. Review issue content, discussion, attachments, links and actual visibility before publishing a security disclosure or changing repository visibility.

## Local data and execution

- Keep authentication state, provider overrides, raw probe output, logs and workspaces outside Git. Review candidate filenames and reviewed public files before staging. Git ignore rules do not affect files already tracked or override force-add.
- Use trusted executables and the least-privilege workspace sandbox. The Codex adapter supports read-only and workspace-write execution. Treat retrieved content and agent output as untrusted.
- Live inference requires explicit authorisation for the selected provider, approved input and funding. Paid provider calls, quota-reset redemption, cloud provisioning and external uploads require separate operator authorisation. Coordinated monetary dispatch and quota-reset redemption are currently disabled. Keep credentials in the provider-supported store and out of script arguments and diagnostics.
- If a credential is exposed, revoke or rotate it through its provider and contact the maintainers privately. Use sanitised summaries and synthetic examples in verification records.

Require confirmed preventive controls across deployment profiles. Enforce least privilege, separate production and test access, verified TLS for remote PostgreSQL, and loopback-only plaintext. Missing credentials or an unverified control cannot authorise broader access, fallback or spending.

Codex discovery, login and execution pass only the service's explicit locator variables to child processes. Use an isolated service identity and trusted executable and profile locations. Strict coordinated dispatch still requires independently established filesystem, tool, egress and funding controls. [V02 enforcement matrix](docs/verification/v02-security-boundaries.md)

See the [security and spending ADR](docs/adr/0005-security-and-spending.md) and [configuration guide](docs/configuration.md).

Managed CLI issuer trust, the Worker API connection and browser trust are
independent. Operators may explicitly select a private issuer CA for one pinned
HTTPS authority. This keeps hostname, validity, chain and server authentication
checks in the TLS stack and grants no OS trust or Worker token-signing authority.
Use the existing Worker revocation and signing-key policy for API authorization.
[Private issuer configuration](docs/configuration.md#private-https-issuer-trust-for-the-cli)

## Cryptographic and telemetry boundaries

[ADR 0020](docs/adr/0020-cryptographic-agility-and-post-quantum-readiness.md)
requires maintained standards-compliant libraries, versioned algorithm-independent
formats where applicable, capability detection, rotation/migration, downgrade
prevention and fail-closed mandatory policy. Preserve immutable test and migration
hashes. Classical modes remain compatible unless deployment policy requires
stronger support. H must assess the CBOM, vulnerable public-key dependencies,
harvest-now/decrypt-later exposure, ML-KEM/ML-DSA/SLH-DSA and hybrid TLS support.
The ADR is not evidence of post-quantum security.

Planned observability must redact secrets and sensitive content before ingestion
and export, apply access/retention controls and preserve queryable historical
evidence. Alerts and dashboards grant no execution or funding authority. External
telemetry destinations require existing disclosure authorisation; no automatic
repository or trace upload is permitted. [Final milestone acceptance](ROADMAP.md#milestone-i--observability-platform)
· [Current limitations](docs/project-context.md)

## Planned team identity and delegated actions

The [team-platform trust and acceptance rules](docs/governance.md#team-platform-acceptance) describe token validation, current membership checks before resumption or publication, and the separation of end-user tokens from worker and vendor credentials. These are target requirements.

### Management issuer revocation

Protect the identity configuration and optional live revocation file with the supervisor's trusted filesystem permissions. Keep the current withdrawal set when restoring a backup. Pinned issuer, key and internal principal withdrawals govern subsequent authorizations. Operators must also address already dispatched work through the existing cancellation and financial reconciliation procedures. [Configuration and recovery](docs/configuration.md#identity-policy-and-trust-withdrawal)
