<!-- ORCHESTRIX P READINESS GENERATED v1 -->

> Historical private diagnostic receipts referenced in this record are not included in the public checkout. Their recorded paths and reported outcomes are preserved; this navigation update does not verify the receipt bytes.
# Milestone P local integration readiness

<!-- BEGIN ORCHESTRIX PLATFORM ACCEPTANCE -->
Platform acceptance: [current evidence](platform-acceptance.md). Verified targets and outstanding native/hosted coverage are listed explicitly; the raw historical audit is retained separately from reconciled exact approvals.
<!-- END ORCHESTRIX PLATFORM ACCEPTANCE -->

Local evidence and regression: verified for the recorded reference environments. Full milestone closure: requires review against the original criteria.

This page supersedes the completed local checks in earlier pending lists; it does not add new acceptance requirements.

## Consolidated evidence

| Area | Recorded outcome |
| --- | --- |
| Native macOS ARM64 | Existing offline suites and static profiles verified in this integration run. |
| Docker Linux ARM64 | Application image/probes and 39 portable tests passed; one macOS-only ACL case skipped on Linux. |
| PostgreSQL identity and privileges | Default/custom maps, runtime transactions, rollback, metadata/DDL/write denials and SCRAM verified. |
| Mounted credentials | Real read-only tmpfs mounts, unsafe-file and symlink refusal, recovery and fresh-process rotation verified. |
| Local TLS and environment separation | Trusted TLS succeeded, untrusted CA/hostname/plaintext refused, all four fixture logins denied cross-environment CONNECT. |
| Live migration failures | Migration 1002 DDL rolled back after interruption. Lost COMMIT reply returned UncertainCommit; status/checksum reconciliation prevented duplicate application. |

## Fresh offline regression

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application | 231 | 0 | 0 |
| Persistence | 87 | 0 | 0 |
| PostgreSQL script | 74 | 0 | 0 |
| Governance integrity tests | 30 | 0 | 0 |
| Portable schema contracts | 3 | 0 | 0 |
| Runner source-preservation regression | 3 | 0 | 0 |
| Native portable baseline | 25 | 0 | 0 |
| Native portable additive suites | 15 | 0 | 0 |

Total: 468 passed, 0 failed, 0 skipped.

Build: {"exit_code": 0, "projects": 9, "warnings": 0, "errors": 0}

## Integrity status

The trusted audit remains exit 1 against the historical base. Its ten protected differences match the previously reviewed session identities. This matching is separate from the raw gate and is not a new approval. No baseline, approval file, protected test or source was changed.

## Closure review, not additional microtasks

- Compare these results with the existing P criteria captured in the integration report directory. No undocumented test is automatically promoted to a gate.
- Other OS/architecture targets, native credential-path acceptance and external target-network TLS remain outside the evidence collected here. Their blocking status comes from the original milestone criteria and chosen support scope.
- Remote CI, trusted-baseline disposition and any actual production/credential operation require their existing approval boundaries. This batch initiates none of them.
- Long-lived pool rotation, additional fault locations and exhaustive image/release hardening are limitations or later work unless the documented criteria explicitly require them now.
- Milestone B is not started by this verification-only batch. Review the consolidated criteria/evidence once before choosing the next implementation batch.

## Evidence and preservation

Integration readiness report (`diagnostics/milestone-p-local-20261203T154928Z-7efe28e7/readiness-report.md`; historical private receipt, not in this checkout) records the commands, raw integrity status, counts and receipt hashes. Detailed logs remain local diagnostics; preserve them before moving machines or publishing claims.

| Receipt | SHA-256 |
| --- | --- |
| `diagnostics/portable-postgresql-local-20261203T132037Z-summary.md` | `815098d44d2f4b66d144f28208401aebd239cdd879deda26470469c4b5446d3a` |
| `diagnostics/portable-custom-20261203T133055Z-d49791/result.json` | `be20543dba5fbf073cc74d10a476348cbf644625c91ec5981fdf3368319c9d2f` |
| `diagnostics/container-acceptance-20261203T140048Z-ef5b51636d92/result.json` | `7fc446a8d4a7fe574776f4ce67ddb265ec8ffcca389df5e30bdf5c686a4a2b84` |
| `diagnostics/mounted-secret-acceptance-20261203T141532Z-cd46d86b35c1/result.json` | `fdbc73e9dbde6e49f3b8603a6733898664253f8b9c7922a81d9af9aae321a33d` |
| `diagnostics/mounted-secret-resume-20261203T142025Z-7697c9dfcee5/result.json` | `5563f17cc480f37c50aa3d096c41559bf70d9cfcb2154731aa0e95e110028ddc` |
| `diagnostics/transport-acceptance-20261203T150428Z-a371a78638ae/result.json` | `0cf843771c813c8e02fc52c92153a88c06587f4e85f413d63cf1b24d2420c359` |
| `diagnostics/migration-fault-acceptance-20261203T153432Z-c86dd05a2bfe/result.json` | `265b0010202996002af7da2cca42efefafcb4cb50d3bcb76e5495d29276c0297` |

The initial mounted-secret receipt remains FAIL and is paired with its successful resume. Earlier packaging/inspection failures remain intact.
