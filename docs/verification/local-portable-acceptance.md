# Local portable acceptance - 3 December 2026

> Historical private diagnostic receipts referenced in this record are not included in the public checkout. Their recorded paths and reported outcomes are preserved; this navigation update does not verify the receipt bytes.

<!-- BEGIN ORCHESTRIX PLATFORM ACCEPTANCE -->
Platform acceptance: [current evidence](platform-acceptance.md). Verified targets and outstanding native/hosted coverage are listed explicitly; the raw historical audit is retained separately from reconciled exact approvals.
<!-- END ORCHESTRIX PLATFORM ACCEPTANCE -->

<!-- BEGIN ORCHESTRIX P LOCAL READINESS -->

## Milestone P local integration review

The local database, TLS, environment-isolation, mounted-secret, and migration fault-recovery checks have recorded acceptance evidence. The milestone integration batch consolidates those receipts and reruns the existing offline regression. See [Milestone P readiness](milestone-p-readiness.md) for current counts, integrity status and the documented acceptance review. Earlier pending lists below must be read with this newer evidence. This does not declare every platform or external deployment verified.

<!-- END ORCHESTRIX P LOCAL READINESS -->


This is the current scoped acceptance record for the local macOS ARM64 and Docker Linux ARM64 runs.
It updates earlier statements that all portable live/container acceptance was pending. Full Milestone P acceptance remains incomplete.

## Verified scopes

| Scope | Recorded result | Evidence |
| --- | --- | --- |
| Default portable PostgreSQL identity | Provisioning, migrations 1001/1002, validation, repeat apply, runtime transaction/rollback, metadata denial and SCRAM checks passed. | Operator summary (`diagnostics/portable-postgresql-local-20261203T132037Z-summary.md`; historical private receipt, not in this checkout) |
| Custom PostgreSQL identity | Migration, runtime, transaction/rollback and four privilege-denial checks passed. Test container removal recorded. | diagnostics/portable-custom-20261203T133055Z-d49791/result.json (`diagnostics/portable-custom-20261203T133055Z-d49791/result.json`; historical private receipt, not in this checkout) |
| Application container | Linux ARM64, UID 1654, default and read-only public-configuration probes, and four notice files verified. | diagnostics/container-acceptance-20261203T140048Z-ef5b51636d92/result.json (`diagnostics/container-acceptance-20261203T140048Z-ef5b51636d92/result.json`; historical private receipt, not in this checkout) |
| Linux portable suites | 25 baseline and 14 P.2 tests passed; zero failed. One macOS-only ACL case was skipped. | diagnostics/container-acceptance-20261203T140048Z-ef5b51636d92/result.json (`diagnostics/container-acceptance-20261203T140048Z-ef5b51636d92/result.json`; historical private receipt, not in this checkout) |
| Real mounted credentials | Migrations and runtime connections used a read-only Docker tmpfs volume. Wrong credentials, unsafe permissions and symlinks were refused; recovery and atomic replacement after password rotation passed. | diagnostics/mounted-secret-acceptance-20261203T141532Z-cd46d86b35c1/result.json (`diagnostics/mounted-secret-acceptance-20261203T141532Z-cd46d86b35c1/result.json`; historical private receipt, not in this checkout) plus diagnostics/mounted-secret-resume-20261203T142025Z-7697c9dfcee5/result.json (`diagnostics/mounted-secret-resume-20261203T142025Z-7697c9dfcee5/result.json`; historical private receipt, not in this checkout) |

The default-identity summary is operator-recorded evidence. The other rows are supported by saved JSON receipts and step logs; consolidation checks their consistency and does not rerun those tests.

## Environment and limits

- Reference host: macOS ARM64; reported .NET SDK 10.0.404.
- Disposable PostgreSQL: Linux ARM64, version 17.12.
- Mounted credentials: synthetic, UID 1654, files mode 0600 and directory mode 0700 on a named tmpfs volume.
- Application processes connected through the disposable database's isolated network namespace using loopback. No remote TLS was exercised.
- Rotation was verified with fresh application processes. Existing connection-pool rotation behaviour is not established.
- Source and Git index preservation was recorded in all four JSON receipts. Custom and mounted-test resource removal was recorded; default-container removal remains unconfirmed by the supplied evidence.
- NuGet audit flags and notice-file presence are not a complete image vulnerability scan or redistribution licence review.

## Preserved failures and integrity state

The first application-container run failed because the external verification context omitted deployment fixtures. The corrected-context run passed unchanged product code and tests. Its original failure record remains intact.

The mounted test first stopped on a missing optional image-user field, then on an overly narrow error-message assertion. The latter record remains FAIL. Its successful resume supplies the remaining permission, symlink and rotation evidence; the initial run has not been relabelled PASS.

The earlier integrity audit remains exit 1 against its older base. The separate local reconciliation was reported as passing. This consolidation changes neither approvals nor baselines and does not claim the raw integrity gate passed.

## Remaining acceptance

1. Verify runtime and migrator isolation across both environment databases on an isolated fixture.
2. Verify TLS success and rejection of untrusted certificates, hostname mismatches and prohibited plaintext. Local TLS fixtures will not by themselves establish remote target-network acceptance.
3. Exercise live interrupted-migration recovery and uncertain-commit reconciliation. Existing synthetic tests remain separate evidence.
4. Verify required additional OS/architecture targets, native Keychain paths, and any chosen host bind-mount or orchestrator-specific secret delivery.
5. Verify long-lived connection-pool rotation behaviour if required by the hosting contract.
6. Complete image/dependency review and any separately authorised remote CI/release gates.

## Receipt identities

Diagnostic links refer to local evidence and may be Git-ignored. Preserve or export the referenced records before sharing or publishing acceptance claims.

| Record | SHA-256 |
| --- | --- |
| `diagnostics/portable-postgresql-local-20261203T132037Z-summary.md` | `815098d44d2f4b66d144f28208401aebd239cdd879deda26470469c4b5446d3a` |
| `diagnostics/portable-custom-20261203T133055Z-d49791/result.json` | `be20543dba5fbf073cc74d10a476348cbf644625c91ec5981fdf3368319c9d2f` |
| `diagnostics/container-acceptance-20261203T140048Z-ef5b51636d92/result.json` | `7fc446a8d4a7fe574776f4ce67ddb265ec8ffcca389df5e30bdf5c686a4a2b84` |
| `diagnostics/mounted-secret-acceptance-20261203T141532Z-cd46d86b35c1/result.json` | `fdbc73e9dbde6e49f3b8603a6733898664253f8b9c7922a81d9af9aae321a33d` |
| `diagnostics/mounted-secret-resume-20261203T142025Z-7697c9dfcee5/result.json` | `5563f17cc480f37c50aa3d096c41559bf70d9cfcb2154731aa0e95e110028ddc` |
