# ADR 0047 · Archive-set and credential epochs

**Status** Owner approved. POSIX archive-set and process credential fencing
implemented. Installed backend cutover and NTFS set coordination remain open.

A custody-controlled set has one inventory and one writer epoch. Each source
and replacement has an exact immutable custody identity. The old writer is
fenced before migration and replacement custody confirms each archive before
activation. Withdrawal changes normal reader policy. Retention still permits
independently approved historical recovery. Retirement requires separate
authority and a verified retention boundary. The earlier single-archive
commands retain their existing contracts.

Credential replacements use a separately controlled active epoch. Publishing
a fence withdraws authority from the existing Worker process. An activation
or rollback pins the intended artifacts and the backend-specific observations
before a replacement process starts. PostgreSQL physical session retirement
and old login refusal require backend authority. Local pool clearing does not
prove server-side revocation. Preserve TLS, OIDC and provider trust and
accounting rules through replacement and recoverable uncertainty.

[Exact owner approval](../verification/v06-owner-approvals/owner-architecture-approval.txt)
· [Deployment controls](../deployment/v06-approved-mechanisms.md)
