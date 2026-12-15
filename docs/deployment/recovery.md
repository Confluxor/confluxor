# Private recovery runbooks

V06 recovery qualification still requires measured duration and the latest recoverable workflow and accounting cutoff for the same isolated restore. Keep operator RTO and RPO decisions open until those measurements exist. The native Windows CMS adapter now implements authenticated archive protection and recovery. Both Windows architectures still require installed restore, upgrade and disposal evidence. [Focused recovery verification](../verification/v06-implementation-closure.md)

Use an authorised private recovery window and retain timestamps, candidate
version, redacted errors, integrity digests and before/after state counts.
Obtain separate approval for live credentials, production actions,
replacement of existing state or rollback to older artifacts.

## Local management queue

1. Pause submissions and stop the supervisor. Confirm that the original
   worker has exited and that no replacement owns the state directory.
2. Preserve a restricted copy of the entire state directory, including
   unpublished temporary files, along with the binary/configuration versions
   and filesystem permissions. Keep the original offline if recovery is
   needed. Temporary files are evidence. They confer no acknowledgement.
3. For normal restart, use the same canonical state path and capacity. For a
   damaged snapshot, select the last validated `tasks-v1.json` from a
   quiesced backup and restore it into a fresh mode 0700 local directory
   owned by the same service identity. Retain the incident copy. If no
   valid snapshot exists, hold admission pending an operator decision.
4. Rehearse startup in an isolated environment and verify readiness and
   known pending/completed IDs. For an ambiguous admission, look up the
   original ID and repeat the same PUT only after validating restored state
   and its cutoff. A stale backup may omit an acknowledged task. Reconcile
   IDs newer than the backup cutoff before resuming, and record any loss.
5. If storage fails again, stop and preserve evidence. Check capacity,
   ownership, free space, the local filesystem and its write/rename behavior.
   Run the synthetic queue fixture before expanding acceptance. A normal
   close/reopen provides limited evidence about crash and power-loss behavior.

## PostgreSQL and uncertain work

1. Stop admission and dispatch. Identify the intended database lineage and
   verify environment, roles, credentials and transport before connecting
   under separately granted authority. Use the existing
   [portable database operations procedure](portable-postgresql.md) and
   [backup/recovery reference](../../scripts/postgresql/README.md).
2. Preserve the database and history for investigation. Restore a
   timestamped backup into an isolated database with separate roles and
   credentials. Verify history, immutable migration hashes, role separation
   and representative state and usage totals. Establish the backup cutoff.
3. Compare each uncertain invocation, lease and reservation with durable
   intent, usage and completion evidence. An expired pre-dispatch fenced
   lease can follow B's recovery rules. Hold ambiguous dispatch for
   reconciliation of the original invocation. A provider timeout or a
   missing acknowledgement does not establish zero usage or grant a retry.
4. Record recovery point, measured recovery time and unresolved operations.
   Rehearse against disposable databases before requesting production
   cutover. Stop if the backup, schema, identity or control cannot be
   established. [B scheduling operations](../implementation/milestone-b.md)

## Release and enforcement recovery

Suspend merge and distribution if checks, rules or attestations drift.
Preserve the current config and trusted evidence privately. Compare the
deployed state to the last approved ruleset and exact source. Revoke affected
publisher credentials only through an authorised operator process. Recheck
the private smoke matrix before resuming. For an artifact rollback use a
previously accepted digest, confirm compatibility with persisted schema and
data, and verify recovery in isolation. Historical migration SQL remains
immutable. Restore or cut over only with an approved recovery point and
operator authority.

## T07 pilot control sequence (offline rehearsal verified)

Only trusted server composition controls workflow stops. They never replace current
membership, exact-revision approval, funding or containment checks. The startup
settings are `CONFLUXOR_MANAGEMENT_ADMISSION`, `CONFLUXOR_MANAGEMENT_DISPATCH` and
`CONFLUXOR_MANAGEMENT_PUBLICATION` (`enabled`/`disabled`), plus the explicit
`CONFLUXOR_MANAGEMENT_DISABLED_PROVIDERS` list. Live environment changes require a
supervised restart; editing a shell variable does not change an already-running service.

1. To drain, stop new admission while allowing already acknowledged work to finish
   and settle. Track waiting work separately; do not invent missing answers to drain it.
2. To freeze new effects, stop dispatch and publication. Wait for bounded in-flight
   operations to return/cancel and collect durable outcome evidence. A stop cannot
   undo an external effect already started or prove zero provider consumption.
3. Keep pending questions, work/dedup identities, leases, reservations, publication
   claims and receipts. Do not delete a claim or clear a reservation to make the
   dashboard look empty. Record any unreconciled effects before backup.
4. Quiesce writes before a consistent database/artifact backup. Record exact source,
   configuration, migration lineage/checksums, backup cutoff and artifact digests.
   Encrypt real backups using an approved maintained mechanism and separate key
   authority; local plaintext synthetic fixtures do not establish this live control.
5. Restore to an isolated database and private candidate-artifact root, using separate
   credentials and no provider/publication egress. Verify identities, scoped questions,
   decisions, deduplication, ledger totals and candidate hashes before reconnecting.
6. Recheck current membership and source/repository authority after restore. A backup
   cannot reinstate a revoked grant or authorize a duplicate uncertain effect. Keep
   publishing disabled until the original stable key and remote state reconcile.
   In the V05 candidate, an authorized original reviewer can retrieve an existing
   receipt while publication is stopped. Once the operator permits publisher access,
   run `candidate reconcile TASK RUN DIGEST` in the engineer CLI to look up an
   already claimed draft. A missing receipt and no matching PR require continued
   investigation. [Claim recovery](../implementation/milestone-t05.md#claim-exists-but-no-matching-pull-request-is-visible).
7. Roll back binaries only to a reviewed immutable artifact compatible with the
   restored schema. Do not roll back migration checksums or automatically drop new
   schema. If compatibility is unproven, hold the service and investigate.

No production restore, credential change or infrastructure mutation is authorized
by this runbook. The T07 evidence records only executed disposable resources.

### V02 engineering stages

After worker interruption, reopen the same private artifact store, catalog revision, Git objects and database. An acknowledged author or review result has a distinct dispatch ID, durable settlement and immutable response reference. Verify all three before reuse. An intent without an attributable terminal result retains its uncertain exposure and cannot authorize another invocation. Waiting human questions retain their revision across restart and hold no worker. Never recover a missing output by substituting an earlier run's bytes or approve a changed draft under an old digest.

Workspace administrators can inspect uncertain team executions and apply a matching durable coordinator receipt from the portal, CLI or management API. Missing or conflicting evidence keeps the reservation unresolved. [Operator procedure](../verification/v05-recovery.md)

For qualified native v4 inference, retain the dispatch's `.native-outcome-ref`
and content-addressed `.native-outcome` under the same trusted candidate
artifact custody. Their presence can resolve a coordinator interruption only
if the Worker had independently observed terminal native usage and verified
the signed final debit before the failure. The authorized workspace or
installation reconciliation path checks the exact dispatch, reservation and
current administrator. It requires no issuer or model traffic. Recovery
updates accounting only. The engineering result and protected review require
their own receipts. A failure before the terminal observation leaves the
original holds for independent reconciliation.

### Encrypted database and artifact archives

Select the existing checked POSIX descriptor adapter or the native Windows private NTFS adapter. Both use the same authenticated CMS archive contract and independent digest approval. Recover in a separate environment with distinct authority and data isolation. Native qualification covers prior-version archives and rollback separately. [V06 recovery disposition](../audit/v06-requirement-dispositions.md#platform-and-governance-implementation-gaps) · [Intel rehearsal](../verification/v06-native-platforms.md#intel-macos-one-host-execution-package)

The POSIX archive adapter uses OpenSSL CMS AuthEnvelopedData with AES-256-GCM and RSA-OAEP/SHA-256. Its versioned classical profile requires a separately approved recipient certificate. The recipient certificate and recovery key must each be an owner-only regular file with one link. The checked file handle supplies the material to OpenSSL. A strict post-quantum deployment needs another qualified recovery profile. Identifier, ciphertext hash, recipient certificate hash, archive purpose, database lineage, source commit and backup cutoff belong together in the recovery authority's protected inventory. Anyone with the public certificate can encrypt data, so an independently approved ciphertext digest is required to authenticate which backup to restore.

1. Quiesce the worker and record unresolved reservations, dispatch and publication claims. Run PostgreSQL 17 `pg_dump --format=custom` for the selected database with a scoped backup identity. Archive the corresponding quiesced artifact store separately. Include all provider mandate, count and inference permit directories in the cutoff inventory. Compare them with the original sender's retained permits before reenabling a restored sender. A missing or older permit does not authorize replay. Reconcile the original dispatch and keep its hold whenever the outcome is uncertain. A database-only logical dump excludes cluster roles and passwords. Check both producer exit codes before protecting their output.
2. Use encrypted scratch storage, a private directory, restrictive umask and owner-only regular files. Keep the recovery private key under separate custody. The backup producer needs access only to the pinned public PEM certificate. The adapter requires Python 3.11+, OpenSSL CMS with the named algorithms, POSIX descriptor passing and a filesystem supporting hard links and directory sync. Absolute input and output paths must resolve through unredirected parent directories. The producing account must trust its own process, executable search path, OpenSSL configuration and working directory.
3. Run the first command for each input. Record the returned SHA-256 against its purpose in the independent inventory. Use a new destination for every archive generation. The plaintext staging files require the same retention and access controls as the source until removed. Inspect private staging after an abrupt host stop.
4. On an isolated recovery machine with provider and publication egress denied, obtain the exact ciphertext digest and recovery grant from the trusted authority. Release the corresponding private key only to the recovery identity, as a bounded owner-only PEM file in a private directory, using the approved mounted-secret facility. The file adapter expects the key to be unsealed for the duration of the operation. Its availability does not prove hardware-backed custody or administrator separation.
5. Run the second command against each encrypted input. Retrieval of the private key requires independent authorization. Authentication failure leaves the final destination absent. A successful command emits a plaintext digest for comparison with the backup inventory. Generate fresh database login credentials and recreate the approved database owner, runtime and migrator grants in a new cluster. Restore into a newly provisioned empty database with `pg_restore --single-transaction --exit-on-error`. Materialize approved artifacts under a fresh private root with path containment. Recheck revocations and all uncertain effects before dispatch, and retire the recovery mount after use.

Before using the POSIX adapter on retained data, run a synthetic protect and recover round trip with the exact OpenSSL executable selected by `PATH`. Require a nonempty CMS archive and matching recovered bytes. The reference Mac's OpenSSL 4.1.0 returned exit zero with an empty streamed AES-GCM CMS result. The adapter refuses that output before publishing it. Use a separately qualified OpenSSL build and repeat the synthetic round trip before attempting a real backup.

```sh
python3 -I -B scripts/postgresql/backup_archive.py protect \
  --profile cms-rsa-oaep-sha256-aes256gcm-v1 \
  --input "$private_dump" --output "$new_ciphertext" \
  --key-material "$recovery_certificate" --approved-sha256 "$approved_certificate_digest"

python3 -I -B scripts/postgresql/backup_archive.py recover \
  --profile cms-rsa-oaep-sha256-aes256gcm-v1 \
  --input "$ciphertext" --output "$new_private_dump" \
  --key-material "$mounted_recovery_key" --approved-sha256 "$approved_ciphertext_digest"
```

For recipient rotation, direct new backups to the newly approved certificate. Preserve authorized old-key recovery for retained archives until they have been independently recovered, re-encrypted, inventoried and verified. Loss of every authorized copy of a recovery key makes its archives unrecoverable. The deployment owner sets retention, recovery time and recovery point commitments using measurements from the actual topology.

### Windows native archive adapter

Use native .NET 10 and the explicitly approved OpenSSL 3 executable, with the default provider and the supporting DLLs and modules in a verified private NTFS installation. Review their artifact provenance and retain the executable SHA-256 separately. Use canonical local NTFS paths. Give the dedicated backup identity only the pinned public recipient certificate and the recovery identity only the separately released matching PEM private key. The inactive serving identity has neither key custody nor a recovery role. Store temporary plaintext and the recovered dump on private encrypted storage. Sweep only owned abandoned staging files after proving the operation has stopped and reconciling uncertain publication against the original target digest.

```powershell
& $NativeDotnet $Worker archive-windows protect --profile cms-rsa-oaep-sha256-aes256gcm-v1 `
    --input $PrivateDump --output $NewCiphertext --key-material $RecipientPem `
    --approved-sha256 $RecipientSha256 --openssl $ApprovedOpenSsl --openssl-sha256 $OpenSslSha256

& $NativeDotnet $Worker archive-windows recover --profile cms-rsa-oaep-sha256-aes256gcm-v1 `
    --input $Ciphertext --output $NewPrivateDump --key-material $MountedRecoveryKey `
    --approved-sha256 $ApprovedCiphertextSha256 --openssl $ApprovedOpenSsl --openssl-sha256 $OpenSslSha256
```

Require exit 0 and compare the returned digest to the independently retained inventory. The Windows adapter has a 30-minute command limit and creates an exclusive destination after OpenSSL completes. Use a new destination if an earlier operation produced an acknowledged archive. If completion is ambiguous, inspect the original destination before any retry.

Proceed on the separately authorized isolated PostgreSQL target. Use native `pg_dump` and `pg_restore` of the qualified major version, a fresh same-lineage cluster and purpose-specific roles. Use the approved protected PostgreSQL client credential channel and verified TLS/SCRAM for remote access. Restore the exact canonical payload with `pg_restore --single-transaction --exit-on-error` under the isolated restore role. Exit and integrity assertions precede Worker access. Verify archive and artifact digests, lineage and migration checksums, restored workflow/approval and financial state, replacement credentials and revoked prior access. Reconcile current membership and uncertain effects before reopening the listener to users. Record the recoverable cutoff and elapsed time from incident start to verified access on the actual target. [Portable PostgreSQL operations](portable-postgresql.md) · [Native Windows checks](windows-native-qualification.md#batch-2-engineering-and-cms-checks)

## Reconcile authority before restored access

Keep the restored listener private and its admission, dispatch and publication disabled during recovery. Obtain the current identity withdrawal document from the trusted supervisor or authority outside the backup. Reconcile workspace-specific membership changes issued after the backup cutoff against authoritative records before reopening workspace access. Use the existing membership administration path and check the restored durable workflow and accounting before changing operational controls.

Configure the recovered Worker's identity `RevocationFile` with the current withdrawal document. Give the recovered Worker the separately confirmed document hash through `CONFLUXOR_MANAGEMENT_RECOVERY_REVOCATIONS_SHA256`. Startup compares the exact bytes before opening the management listener. Per-request authorization rereads the file and requires it to include the startup withdrawals. A file missing at runtime or omitting a startup withdrawal denies identity authorization. Record the current authoritative digest again before each recovered restart. The supervisor controls the digest. The independent membership authority must verify the completeness of its current records.

For a database-backed workspace recovery select a private, absolute `CONFLUXOR_MANAGEMENT_RECOVERY_MEMBERSHIP_FILE`. Supply `CONFLUXOR_MANAGEMENT_RECOVERY_MEMBERSHIP_SHA256` and `CONFLUXOR_MANAGEMENT_RECOVERY_CUTOFF_SHA256` through the trusted supervisor. The first pins the exact current authority document and the second is the independently reviewed cutoff identity. Configure the withdrawal inputs separately. Disable admission, dispatch and publication and omit bootstrap settings. Keep the recovered database isolated from other writers.

The bounded version-1 membership document uses `Version`, `CutoffSha256`, `Cutoff`, `ObservedAt` and `Events`. Use the exact approved UTC cutoff, the current trusted observation time and every membership event for every recovered workspace in authoritative workspace-time order. Each event supplies `Membership` (workspace, principal, revision, role and status using their canonical record field names), `Actor` and `RecordedAt` at database precision. The restored database history must be an exact prefix. The scheduler replays missing events after the cutoff using actual administrator and self-acceptance rules, appends the correlated custody evidence and requires a commit acknowledgement before opening. No trusted source is inferred from deployment configuration or a backup. If the post-cutoff history, scope or current authoritative access records are incomplete, keep access fenced.

A write that committed without acknowledgement may already have replayed membership events. Retain the digests and inspect the exact original state before retry. A subsequent exact recovery can recognize the committed history without duplicating membership revisions. Current authority and replacement credentials must be externally confirmed again before resuming operations. The historical loopback disposable test can still demonstrate the withdrawal-only contract with all effects fenced. The production recovery path requires both scopes of current authority.

Resume a confirmed workflow only after the existing receipt and membership checks allow it. Keep uncertain effects fenced. Reconcile their external outcomes before attempting another invocation or draft publication. [Configuration](../configuration.md#identity-policy-and-trust-withdrawal)

## Windows cutoff, upgrade and rollback

Use portableV1 and PostgreSQL 17 under the current deployment contract. V05 on main at `c4088d84` used the portable 1014 catalog in the recorded Linux upgrade and recovery. It refused the Windows management service. A Windows rollback needs an earlier supported and verified Windows V06 artifact and its own captured cutoff, including configuration without secrets. Run database-only migration compatibility separately when moving a V05 logical dump. The native 1001–1018 catalog remains append-only. [Historical native upgrade evidence](../verification/v06-deployment-lifecycle.md)

1. On the separately authorized isolated deployment, fence admission, dispatch and publication. Record leases, reservations, draft claims and unresolved exposures, then stop the actual SCM service and verify the process exited. Quiesce database writers, reconcile the guest broker under the exact engine identity, and keep the release, trust policy, input Git revision and SQL migration checksums pinned. If an interrupted guest create has no proven outcome, preserve the receipt and hold the cutover.
2. Use native PostgreSQL 17 `pg_dump --format=custom` over the approved isolated connection. Under the proper restricted Windows identity, use the cutoff adapter to capture the private queue and candidate directories. The adapter opens the checked management ownership file to exclude a running service. It accepts the durable queue, candidate metadata, diffs, output receipts, and loose candidate Git objects. Reconcile any unexpected file before capture. Keep the exact independently pinned bare source available for draft revalidation. Store interrupted staging and unresolved guest evidence separately from the restorable runtime state.
3. Use the [native CMS command](#windows-native-archive-adapter) to encrypt the PostgreSQL dump as `database.cms` and captured state as `runtime-state.cms`. Protect both plaintext staging files. Use independently approved key material for each archive purpose and record the historical keys and digests separately. Supply the reviewed rollback package as `release.zip`. Prepare a private descriptor with exactly `version` (1), `revision` (full Git revision), `cutoffUtc` (the verified UTC snapshot time), `lineage` (`portableV1`), `latestMigration`, `migrationSha256` (applied migration checksum), and `releaseSha256`. Bind those values to the scoped dump and validated artifact. The sealing command measures the three fixed leaves and creates `cutoff.json` exclusively. An independent custodian approves its SHA-256.
4. Verify the approved cutoff in a separate recovery directory. Authenticate and recover each CMS archive using the ciphertext digests from that cutoff. Restore PostgreSQL into fresh approved roles and an isolated empty same-lineage database. Rehearse `pg_restore --single-transaction --exit-on-error`, portable migration `plan`, `apply`, and `validate` with isolated tool and runtime credentials. Confirm the exact expected lineage, cutoff, environment, instance, schema and grants before starting the Worker; portable operations refuse a different target identity. Import runtime files only with the recovery command below. A complete restore has both expected byte evidence and a matching `restored.sha256`. An interrupted restore leaves its fresh staging tree for separate operator disposition.
5. Stage a fresh reviewed SCM configuration using that database, the restored state and candidate directories and replacement runtime, management, guest and TLS credentials as applicable. Verify ready under the restricted identity with effects fenced. Confirm previous access is denied and separately reconcile current workspace membership, withdrawals, unresolved effects and reservations before reopening the service. Confirm the archive and restore outputs with the independent custodian.
6. For a failed upgrade, hold both deployments fenced and preserve the failed target and logs. The original deployment or a fresh verified prior cutoff under the compatible Windows artifact is the rollback path. Never reverse historical migrations or point the prior binary at the failed upgraded cluster. If any post-cutoff admission, reservation, settlement, invocation or publication occurred, preserve its original authoritative database/artifacts and reconcile it separately. A cutoff restore cannot attest later writes.

```powershell
dotnet $worker cutoff-windows capture-state --queue-directory $stoppedQueue --candidate-directory $candidateRoot --output $runtimeTar
dotnet $worker cutoff-windows seal --directory $cutoffDirectory --descriptor $descriptor
dotnet $worker cutoff-windows verify --directory $cutoffDirectory --approved-sha256 $independentCutoffDigest
dotnet $worker cutoff-windows restore-state --input $recoveredRuntimeTar --approved-sha256 $authenticatedPlaintextDigest --destination $freshPrivateDirectory
```

For representative RTO/RPO, predefine the clock source, incident start (loss of verified service), externally acknowledged transaction watermark, selected backup schedule, representative database and candidate/Git volume, expected concurrency, and recovery target OS/CPU/storage. Measure time to verified replacement access with reconciliation complete, including retrieval and authorization time, and the difference between the last independently corroborated acknowledged watermark and latest intact recoverable watermark. Record release and transport hashes, expected custody delays, write-loss interval and still-unresolved effects. Synthetic component timing supplies no representative RTO or RPO value.

### Guest interruption and ownership

A live broker holds an exclusive directory lock. A subsequent connection checks the daemon and the exact durable record before any workload can start. A container with the same name and different labels remains untouched. An unacknowledged create with no object or ID remains blocked because absence can race an outstanding daemon request. Preserve the private receipt, quiesce the guest broker and obtain independent proof of the original daemon's final state under the approved recovery operator. Do not migrate an unresolved receipt to another daemon. The confined container and temporary archive hold no product credentials or authority. Guest cleanup cannot release provider reservations or authorize retries for unresolved provider or publication effects.

## Resume POSIX CMS recipient migration

Use a recovery identity in an isolated owner-only encrypted scratch directory. Use a separate scratch directory per archive and preserve the prior approved ciphertext and key. Prepare a private JSON plan with these exact fields:

- `version` is 1, `profile` is `cms-rsa-oaep-sha256-aes256gcm-v1` and `purpose` is `database`, `runtime-state` or `governance-evidence`.
- `sourceCiphertextSha256` and `sourcePlaintextSha256` are the independently attributed prior ciphertext and recovered contents.
- `previousKeySpkiSha256` is the SHA-256 of the old key's public DER SubjectPublicKeyInfo. `replacementCertificateSha256` pins the exact replacement public PEM.

The custodian supplies the plan's SHA-256 separately. Run the command with argv paths to private files. The producer selects the already supported public-certificate input for new backups after the replacement is independently authorized. Keep the old reader for any retained historical version that needs it.

```sh
python3 -I -B deploy/recovery/rotate-cms.py stage \
  --scratch "$rotation_scratch" --plan "$rotation_plan" --approved-plan-sha256 "$approved_plan_sha256" \
  --source "$prior_ciphertext" --replacement-certificate "$new_certificate" --recovery-key "$old_recovery_key"
python3 -I -B deploy/recovery/rotate-cms.py confirm \
  --scratch "$rotation_scratch" --plan "$rotation_plan" --approved-plan-sha256 "$approved_plan_sha256" \
  --source "$prior_ciphertext" --replacement-certificate "$new_certificate" --recovery-key "$new_recovery_key" \
  --approved-replacement-sha256 "$custodian_ciphertext_sha256"
```

The first action records the approved intent and creates one staged archival ciphertext. The second independently verifies the replacement key and the exact recovered plaintext against the plan and records the verified receipt. If a staged file exists without a receipt, the operator confirms those exact bytes through the custody channel before continuing. A corrupt receipt or changed bytes refuse. Interruption can leave plaintext or implementation staging files in the private encrypted scratch. Reconcile exact ownership and remove those only after proving the process is stopped and the required copy is independently recoverable. The command never deletes prior archives or recovery keys, changes active-writer configuration or updates an external custody store. Use the native adapter for Windows NTFS. The resumable state journal is available on POSIX. [Independent custody](governance-custody.md)

### Restore executable ownership before reopening dispatch

Keep a dedicated engine and its private durable launcher directory together. The optional Docker Build configuration requires an absolute mode-0700 ownership directory on durable local storage and the exact approved engine ID. Keep the same directory and socket when restarting. Linux checks require confirmed rootless mode. The next Worker startup recovers acknowledged objects by label and immutable ID. An absent object with an unacknowledged creation, or any ambiguous owner record, keeps execution closed. Preserve the intent and investigate through the exact engine; do not remove arbitrary records to reopen dispatch. Linux operators can use the existing launcher recovery command for an already stopped, approved instance. Preserve durable operation results, including an explicit unknown, separately from scratch.

The Windows SCM stop controls only the Windows host and SSH helper. Keep the paired Linux guest broker and Worker together and retain broker evidence on the guest. Broker readiness requires its exact engine and orphan reconciliation. An unconfirmed resource result gives no authority to launch the same operation again. [Focused procedure](../verification/v06-focused-recovery.md#owner-native-focused-procedure)

## V06 trusted Git and publication continuation

Enable trusted POSIX Git only with a service-owned private output root and a
trusted Python 3.9+ interpreter. The Worker selects `/usr/bin/python3` by
default. A deployment can set `CONFLUXOR_ENGINEERING_POSIX_PYTHON` to an
approved absolute path. Windows uses the existing private NTFS roots and
Job Objects. Git and the interpreter run under the service identity.

Use the exact candidate Worker during restart. Private `git-scratch-v1`
tickets, acknowledged directory identities and native locks establish
ownership. An active or ambiguous scope blocks deletion. Historical
unticketed scratch requires individual review. Leave confirmed, immutable
candidate artifacts available to the recovered scheduler.

Apply migration 19 or portable 1019 through the existing migrator before
enabling new draft publication. An existing branch claim can continue only
when the configured trusted GitHub publisher explicitly approves
`BranchContinuationApproved` for an exclusive mutation namespace, with
current caller/workspace authority, exact approval and current remote
repository/base/branch checks. The explicit publish operation can continue
a branch-only claim. Reconcile remains read-only remotely and can recover
the existing exact draft. An uncertain draft stays held when no draft is
visible. Unsupported provider observation remains unresolved and preserves
financial exposure. [V06 verification scope](../verification/v06-execution-recovery-completion.md)

## Windows single-archive CMS recipient rotation

Use the same V1 CMS custody plan as the [POSIX procedure](../../deploy/recovery/rotate-cms.py).
The old and replacement keys remain under separate custody. Specify the
approved initial ciphertext and recoverable plaintext hashes, old key
SPKI hash, replacement certificate hash and purpose in the plan.
Keep the approval digest outside the rotation directory. Use an
existing private local NTFS directory and the independently pinned
Windows OpenSSL executable in its private tool tree.

From the old custody session, run the installed Worker with:

```text
archive-windows rotate-stage --scratch PRIVATE_NTFS_DIRECTORY --plan PLAN_JSON
  --source SOURCE_CMS --replacement-certificate NEW_CERTIFICATE --recovery-key OLD_KEY
  --approved-plan-sha256 PLAN_SHA256 --openssl OPENSSL_EXE --openssl-sha256 TOOL_SHA256
```

Run the same parameter sequence with `rotate-confirm`, the new private
key and `--approved-replacement-sha256 REPLACEMENT_SHA256` after its exact
digest has been confirmed independently. The original archive is read
under the existing custody boundary and remains recoverable. Stage and
confirmation serialize on an exclusive private NTFS handle and publish
same-directory receipts without replacing an existing name. A confirmed
receipt is recoverable after restart. If ciphertext exists with no stage
receipt, have the new custodian approve the exact digest and confirm
decryption to the originally approved plaintext digest to recover the
missing checkpoint. If a receipt differs from the bound operation,
preserve the private staging state and investigate the disagreement.

This command rotates one archive. A sequence with separate private
directories preserves each plan and proof. Atomic multi-archive writer
cutover, reader withdrawal and old-key retirement require separate
authoritative coordination. Do not withdraw access or delete a historical
key based on the staging message. Validate interruption, NTFS durability,
and independent key custody on both Windows target architectures before
operational use. [Synthetic native procedure](../../tests/independent/platform/windows-cms-rotation/rotation.ps1)
