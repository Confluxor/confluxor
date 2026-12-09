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

The native Windows archive adapter adds a single inventory with an exclusive
NTFS lock and write-through publication of each inventory state. The
Windows confirmation digest has its own versioned byte format. A separately
approved recovery path retains access to historical custody after normal
reader withdrawal. The Worker binds an OIDC configuration and TLS leaf to
the same bytes it loads, and passes the approved PostgreSQL root collection
directly to Npgsql. Observing withdrawal clears the local pool during Worker
shutdown. Installed trust transitions and database server-side login and
session revocation remain separate controls.

The optional local PostgreSQL login operator uses the existing epoch lock and independently pinned public credential version. It preserves server audit settings and requires separately authorised replacement staging. Backend phase acknowledgements remain separate from independent login and checkout proofs. Native qualification must demonstrate both lineages. [PostgreSQL login cutover](../deployment/postgres-login-cutover.md)

Stock Worker runtime pools enrolled in PostgreSQL login or trust epochs hold the shared credential coordinator for each checkout through physical return. The exclusive epoch fence waits for quiescence by refusing an overlapping activation. After fencing, the Worker retires the source, clears pooled idle connections and stops. The backend-specific proof still requires disappearance of the former PostgreSQL session identities and independent new trust or login checks. [Enrolled pool retirement](../deployment/postgres-login-cutover.md#retiring-enrolled-postgresql-pools)


The opt-in POSIX direct listener binds exact topology at epoch initialization.
The Worker releases its exclusive listener lease after host disposal. Once
fenced, an operator takes the same lease and observes a real loopback TLS
exchange plus former-client-trust denial. The coordinator requires the exact
confirmed journal before publication. A retained rollback intent prevents
forward publication. Activation of Kestrel and the actual target configuration
receive independent native evidence. [Managed listener cutover](../deployment/management-tls-cutover.md)

An enrolled OIDC transition requires an observed stock authorization matrix and
a private durable receipt. The selected active marker pins the observed floor.
A rollback must retain withdrawals from already confirmed observations.
[Managed OIDC cutover](../deployment/management-oidc-cutover.md)

A same-profile withdrawal binds one linked non-owner principal and an
exact additive floor without changing any backend artifact. Its confirmed
receipt gates both forward publication and preimage restoration. Both keep
the new withdrawal floor. [Same-profile procedure](../deployment/management-oidc-cutover.md#withdraw-a-principal-without-changing-the-profile)

An opt-in POSIX provider withdrawal retains the old envelope bytes, records
local retirement under the fenced credential coordinator, and carries the
retired UUID in every subsequent active epoch. Terminal activation separately
requires the operator's pinned observation of upstream denial. The coordinator
cannot authorize restoration of that old version through this cutover.
[Provider withdrawal procedure](../deployment/v06-approved-mechanisms.md#retire-one-posix-provider-version)
