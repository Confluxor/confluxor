# PostgreSQL 17 security setup

This is the legacy macOS operator workflow, not a universal deployment
requirement. Use the [portable PostgreSQL procedure](../../docs/deployment/portable-postgresql.md)
for explicitly selected fresh portable identities. Neither source recovery
approval nor offline test success authorises a live operation.
[Current evidence and open gates](../../docs/project-context.md)

## Historical Build exposure preview

Use [the exposure query](preview-stranded-build-exposure.sql) on a verified
disposable recovery copy after applying migration 52 or 1052. Set
`confluxor.preview_workspace` in the same connection to the exact workspace
UUID. The read-only transaction reports each old reservation separately by
job, dispatch, lease and account. It shows potential occupancy release and
assumed token exposure for stranded subscription work. Metered, prepaid and
other consumption remain in the retained column. Preserve the report under
private recovery custody. A preview cannot change an installed database or
authorize a historical settlement.

These scripts reproduce the dedicated local cluster configuration recorded in [Phase 8.2](../../docs/implementation/08.2-database-security.md). The reported 46 live checks were run against the earlier manual setup. Repository scripts have offline fixture evidence. [Verification](../../docs/verification/phase-08.2.md)

## Before running

Use a dedicated Homebrew PostgreSQL 17 cluster on macOS and a maintenance window. Run as the OS account that owns the PostgreSQL service and can connect as its existing socket superuser. Stop application and agent sessions and pause other database, Keychain and configuration changes. Reload affects new connections. Existing sessions must be drained separately. Initial inspection uses the `postgres` maintenance database on the `/tmp` socket.

Have Bash, Python 3.9 or later, PostgreSQL 17 `psql`, `pg_ctl`, `pg_config` and the matching `libpq.dylib`, and Apple Swift command-line tools. PostgreSQL tools are found as a matching set on PATH or via `brew --prefix postgresql@17`. The cluster must listen on both loopback IP families at port 5432, use only the `/tmp` socket directory, use English PostgreSQL messages, disable TLS and use SCRAM password encryption. Set up those cluster prerequisites separately if absent. Review server-side statement capture, auditing and instrumentation before provisioning. The credential script refuses server preload libraries on new provisioning and temporarily suppresses stock statement logging and activity capture for the password transaction.

The managed user directory is `$HOME/.engineering-orchestrator` (0700). Keep it outside the checkout. The default legacy file-based Keychain must be the intended unlocked Keychain. Credential scripts build a private stable helper there if absent. Keep the same binary for Keychain access control. The helper runs without Keychain prompts. Authorise that specific helper through Keychain Access if existing item ACLs require it. Preserve the item and review duplicate service matches or entries held in another Keychain.

## Reproduce the setup

Run each command and check its result before proceeding.

```bash
bash scripts/postgresql/inspect.sh
bash scripts/postgresql/prepare-recovery.sh
python3 -I "$HOME/.engineering-orchestrator/postgresql-recovery/rollback.py" --check
bash scripts/postgresql/harden-authentication.sh --apply CONFIRM_AUTHENTICATION_CHANGE
bash scripts/postgresql/configure-roles.sh
bash scripts/postgresql/configure-databases.sh
bash scripts/postgresql/provision-credentials.sh
bash scripts/postgresql/verify-security.sh
```

The inspection is read-only. Recovery preparation validates and backs up the six-rule trust baseline. Hardening first checks the backup, stages the 13-rule file, validates it through PostgreSQL's parser, reloads, then checks fresh socket and TCP administrator access and SCRAM challenges. Harden first to prevent trust-based impersonation of the new login roles. These entry points are invoked by the operator. [PostgreSQL 17 authentication rules](https://www.postgresql.org/docs/17/auth-pg-hba-conf.html) · [Parser view](https://www.postgresql.org/docs/17/view-pg-hba-file-rules.html)

Database configuration can create missing databases using `template0`. If inspection reports an existing pristine database, decide whether to adopt it and use:

```bash
bash scripts/postgresql/configure-databases.sh --adopt-empty CONFIRM_ADOPT_EMPTY
```

Adoption requires a stock empty database owned by the socket administrator with the stock database and public-schema ACLs. For managed databases the script checks exact owner, database ACL and public-schema ACL, as well as cleanliness. A creation interrupted before the ACL transaction can leave an administrator-owned database with connection limit zero. Inspect it and use explicit adoption if it matches. The per-database hardening transaction activates only the expected connection grants.

On an already hardened host, keep the original recovery materials. Run inspection first. If hardening reports the expected active rules, it leaves the file untouched. An earlier manual backup may use a different format. Keep it and its rollback procedure. A hardened file cannot supply the original trust baseline for a new backup. Exact role and database configurations are safe to rerun. Credential provisioning checks for four distinct existing passwords and fresh SCRAM logins before reporting a verified no-op. Authentication variants, partial role sets, mixed credential state, unexpected grants or databases with application objects require review.

## Security verification modes

```bash
bash scripts/postgresql/verify-security.sh
bash scripts/postgresql/verify-security.sh --mode provisioning
bash scripts/postgresql/verify-security.sh --mode operational
```

The first two commands are equivalent. Use provisioning mode for the 46 checks on the empty configured databases. Use operational mode for the expected 48 checks when either database has application schemas, tables or migration history. Both modes verify the exact cluster security configuration before credential retrieval and exercise the same SCRAM, denial and administrator access checks. An invalid mode exits before local setup or database probes.

Use the maintenance window described above. In operational mode, the verifier checks that the exact generated schema and temporary relation names are absent after the rollback-only probes. It compares selected catalog metadata in each database before and after the probes. Concurrent DDL or grant changes can cause a mismatch. A passing comparison covers the captured catalog fields. DatabaseMigrator validates migration history, checksums and migration-specific privileges. [Selected metadata and limits](../../docs/implementation/08.3.4-live-verification.md)

Both modes can create the protected operator directory and lock file. After preflight, the default Swift backend may compile and install the stable private Keychain helper if it is absent. The verifier requests existing items with `get` only and performs no credential assignment, rotation, deletion or repair. A missing or inaccessible credential fails verification. [Local filesystem effects](../../docs/implementation/08.3.4-live-verification.md#local-filesystem-effects)

The operator's first live operational run stopped during initialisation before any assertions. PostgreSQL 17.12 returned exit code 0 from administrative SQL and wrote `WARNING: password file "/dev/null" is not a plain file` to stderr. The operator reproduced the warning in `postgres`, `engineering_orchestrator` and `engineering_orchestrator_test`. An empty regular file removed the warning in all three.

Each operator command that connects to PostgreSQL now supplies its administrative `psql` sessions and libpq probe workers with the same empty mode `0600` file in a private mode `0700` temporary directory. The parent removes it when the command returns or raises an ordinary exception. Strict stderr checks and direct libpq password injection still apply. Standalone rollback uses `pg_ctl` without connecting through either client.

The operator verified the correction live. The next run reached all 48 assertions and returned 15 passes and 33 failures, with zero skips. All four Swift-backed credential retrieval checks failed. The remaining failures were the independence check and checks dependent on those credentials. Clean-install provisioning scripts have offline fixture evidence. [Live evidence and acceptance](../../docs/verification/phase-08.3-live.md)

## Native Keychain retrieval

The explicit `native` backend calls `/usr/bin/security find-generic-password -a ROLE -s SERVICE -w` with the documented service and account pairs and a 20-second deadline per lookup. It requires exit zero and empty stderr. It accepts exactly 64 ASCII hexadecimal bytes in either case and removes at most one final LF. Captured output stays private. The verifier reports a fixed classification for timeout, subprocess execution failure, Keychain access restriction, item unavailable, unexpected output format or other retrieval failure. Known Apple status codes distinguish access restrictions and item availability. The verifier uses the selected backend for the entire run. The default Swift helper and provisioning workflow remain available. [Apple native command source](https://github.com/apple-oss-distributions/Security/blob/main/SecurityTool/macOS/keychain_find.c) · [Apple status codes](https://developer.apple.com/documentation/security/security-framework-result-codes)

Run native retrieval in the interactive macOS session for the service owner. The Keychain's existing search list and access policy govern whether the item can be read and whether macOS prompts. This backend does not specify or change an item ACL. Unattended login or service access has no acceptance evidence. Interactive native retrieval and authentication passed in the final Milestone A run. [Final acceptance](../../docs/verification/milestone-a-final.md) [Apple Keychain implementations](https://developer.apple.com/documentation/Technotes/tn3137-on-mac-keychains) · [Apple native command source](https://github.com/apple-oss-distributions/Security/blob/main/SecurityTool/macOS/keychain_find.c)

```bash
bash scripts/postgresql/verify-security.sh --mode operational --credential-backend native
```

The standalone operational verifier includes rollback-only DDL privilege probes in both databases. The milestone command below uses observational production checks.

## Milestone A live acceptance

Run `bash scripts/verify-milestone-offline.sh` first, then run this from the checkout in the maintenance window as the service owner. Migration 1 must already be applied to test. For a fresh test database, see the [dedicated cluster installation sequence](../../docs/installation.md#fresh-dedicated-cluster).

```bash
bash scripts/postgresql/verify-milestone.sh --environment test --authorize CONFIRM_TEST_MIGRATION_AND_FIXTURES --credential-backend native
```

The literal authorisation covers migration and fixtures on the dedicated test database, retrieval of the four existing passwords for authentication verification, and production read-only catalog and migration history comparisons and authentication probes. Other targets are rejected before build, credentials or database access. The command checks operational security, plans and applies pending migration 2 on test, verifies source and embedded checksums, and exercises the repositories and runtime privileges. It creates a private local operator lock if needed. It forwards only purpose-bound test credentials via private pipes to the test harness. Production changes, credential changes and inference require separate authorisation.

A complete report includes all 48 operational assertions and all 11 live persistence groups, including scoped fixture cleanup. It also confirms production metadata equality. The production observation covers selected catalog metadata and migration history, while the fixture checks use actual runtime and migrator sessions on test. The command stops if a prerequisite fails. It records failed or skipped checks and reports any uncertain commit for reconciliation before another attempt. Diagnostics contain a fixed operation, category and allowlisted SQLSTATE when available. Preserve the local sanitised report and its synthetic fixture identifier if reconciliation is needed. Use the exact fixture project and task identities shown in the implementation and test harness when inspecting residue. Before repeating the command, confirm migration outcomes and checksums, fixture cleanup and production metadata preservation. Reconcile any unacknowledged commit first. [Acceptance and fixture scope](../../docs/implementation/08-milestone-a.md#operator-acceptance)

## Partial failure and rollback

The Keychain accepts create-only items. Once all four are stored, PostgreSQL assigns four locally derived SCRAM verifiers in one transaction. If a Keychain write, database command or final login check fails, the command leaves existing entries in place and treats the database commit outcome as uncertain. Rerun the credential script only to compare state through its preflight and SCRAM checks. If it reports a partial state, stop. An administrator must reconcile which items were newly added and whether PostgreSQL committed. Use status and presence checks and authorised Keychain tools with values concealed. Restore the original empty state only when the four database passwords are confirmed absent and the affected Keychain entries are positively identified as belonging to the failed attempt. Preserve existing or uncertain credentials and use a separate authorised recovery procedure. These setup scripts provide no rotation or deletion command.

The generated rollback is independent of the database login and repo. Run as the service owner with Python and PostgreSQL 17 `pg_ctl` available. It checks the protected backup and uses `pg_ctl reload`.

```bash
python3 -I "$HOME/.engineering-orchestrator/postgresql-recovery/rollback.py" --check
python3 -I "$HOME/.engineering-orchestrator/postgresql-recovery/rollback.py" --restore CONFIRM_RESTORE
```

**Restoring the original file enables insecure trust authentication.** Keep application and agent processes stopped, validate administrative access and reapply reviewed hardening before resuming work. A reload request is asynchronous. If a hardening or rollback command was interrupted, compare the on-disk state with fresh access checks before proceeding. Unknown files are preserved for manual review. Recovery storage uses 0700 for the directory and executable, 0600 for the SHA-256 metadata and backup, and a same-directory atomic file replacement. The hash detects backup corruption under the assumption that the service owner's home directory is trusted.

## Offline checks

```bash
python3 -I -B scripts/postgresql/test_offline.py
bash scripts/verify.sh
bash scripts/verify-milestone-offline.sh
```

The script suite uses synthetic credentials, fake executables and temporary directories. The application verification may use configured NuGet feeds for restore and audit. The live security verifier is a separate operator command. Its schema and temporary-table probes run in transactions that roll back in both modes. [Security boundaries](../../docs/architecture/database-security.md)

To consolidate existing local console captures, retain the output from `bash scripts/verify.sh` and `python3 -I -B scripts/postgresql/test_offline.py`, including stderr, in protected paths outside the checkout. Supply those paths to `python3 -I -B scripts/milestone_report.py --dotnet-log /path/to/dotnet.log --scripts-log /path/to/scripts.log`. Include `--live-log /path/to/live.log` after the live command. The report reads the fixed summaries and prints counts and acceptance status without relaying raw lines.

### Independent governance export

Run `psql -X -q -w -f scripts/postgresql/export-governance.sql` from the separately controlled custodian environment with an explicitly selected, purpose-bound connection using VerifyFull for remote access. Deliver authentication using an approved private file. Capture stdout to a new private file. The command takes one read-only consistent snapshot. The output contains only typed operational and privileged exception evidence, without provider responses, prompts or external issue bodies.

Protect the resulting snapshot with the existing [encrypted archive procedure](../../docs/deployment/recovery.md). Retain the ciphertext and its approved digest under custody independent of the Worker account and database runtime role. Verify recovery by checking the separately retained digest and comparing the recorded stream identities and sequence ranges. Never grant the Worker access to the custodian output, recovery key or digest authority. A snapshot cannot recover an event already removed before collection. Review cadence and audited source retention together.

On migration 17 or 1017 and later, the owner-only governance archive is populated in the same transaction that commits each typed operational event. Outbox pruning does not prune this archive. Upgrade backfills the rows still present at the cutover. It cannot recover rows already expired by a prior deployment. The export also includes the authoritative sealed draft approval and presence of a claim or receipt. An unmatched claim is marked `effect-unconfirmed` and requires reconciliation before any retry.

An independent custodian must administer the recovery key, immutable archive storage and the independently recorded ciphertext digest. Use separate account authority from the product-host administrator. A different SSH alias, operating system username or synthetic key within one administrative trust domain is insufficient evidence. The app administrator can supply the consistent source backup or export and the custodian uses its public CMS certificate for ingestion. The key and approved digest never need to be available to the product host. Custody relocation does not retroactively establish complete capture of source events.

### Custody handoff

1. The product-side operator supplies a transaction-consistent backup or typed export and the candidate/deployment identity. The custodian chooses the archive object name and receives the source through the approved private handoff.
2. In the custodian's owner-only staging directory, run `backup_archive.py protect` with the approved public recipient certificate and its separately registered SHA-256 digest. Record the resulting ciphertext digest, exact source identity, cutoff, stream sequence ranges and object retention deadline under the custodian's separate authority.
3. Move the ciphertext to the custodian-owned append-only destination using its independent storage identity. The application runtime and the application administrator must have no deletion, replacement or key-recovery rights there. The recovery custodian supplies the private key only during an authorized isolated restore.
4. Run `backup_archive.py recover` with the independently retained expected digest. Reject a modified copy, verify a matching copy byte for byte, and verify that the application identity cannot read the recovery key or alter the retained object. Record administrative controls separately from database-role denials.

The application deployment does not automate deletion of the primary governance archive after export. Its size, retention and separately authorized disposal remain deployment obligations.
