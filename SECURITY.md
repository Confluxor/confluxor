# Security

## Reporting a vulnerability

Contact a project maintainer privately through an established private channel. Include the affected revision, a concise reproduction using synthetic data, and the potential impact. Redact credentials, account and session identifiers, private paths, prompts, responses and balances. Keep reports containing sensitive material out of public issues and Git. A dedicated reporting address has yet to be established.

## Local data and execution

- Keep authentication state, provider overrides, raw probe output, logs and workspaces outside Git. Review candidate filenames and reviewed public files before staging. Git ignore rules do not affect files already tracked or override force-add.
- Use trusted executables and the least-privilege workspace sandbox. The Codex adapter supports read-only and workspace-write execution. Treat retrieved content and agent output as untrusted.
- Live inference uses subscription capacity. Paid provider calls, quota-reset redemption, cloud provisioning, and uploads of repository content or execution traces require explicit authorisation. Keep credentials in the provider-supported store and out of script arguments and diagnostics.
- If a credential is exposed, revoke or rotate it through its provider and contact the maintainers privately. Use sanitised summaries and synthetic examples in verification records.

See the [security and spending ADR](docs/adr/0005-security-and-spending.md) and [configuration guide](docs/configuration.md).
