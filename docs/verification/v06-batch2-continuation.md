# V06 Batch 2 continuation

Starting revision `c58747a6b210ce318645276cb5190b037cd71740`, branch `milestone/v06`. Primary main `c4088d84b8ce9f28846b138abba3ae5d2a51d727`. The owner adopted five commits, 40 files and five additive protected files with protected post-image, immutable, Core and Git integrity passing. The receipt directories are `~/orchestrix-v06-batch2-adoption.9WD7ALJc` and `~/orchestrix-v06-batch2-native.IVG5i6U8`. The focused run is `native-state/v06-product-batch2.MkJkgOdy` under the native directory.

## Owner-native evidence at the starting revision

- The focused receipt contains 11 passing steps, two marked unavailable supervisor and one additive observer failure. The original uninstrumented shared-client fixture independently passed one body with no failures, errors or skips. It passed one completed Build, stable API/CLI reporting equality, financial adjustment/version conflict, installed portal chart parity, keyboard operation and logout.
- Installed joined pilot restore and reporting server each passed one body. Browser reporting passed 14 with zero failures and skips. The earlier reporting server stall did not reproduce on the owner's terminal. GUI launchd lifecycle and all five final repository integrity steps passed.
- All eight initial Batch 1 failures have scoped passes across their respective remediation revisions. Each result applies to its recorded revision, scope and platform. Cumulative exact-candidate acceptance remains open.
- GUI/default launchd bootstrap and cleanup exited 0 with an execution marker. The user domain was accessible and refused default-session bootstrap with exit 5. Explicit Background launch succeeded with bootstrap/last exit/cleanup all 0 and an execution marker. The previous wrapper used successful default-session probes only. It omitted the full Worker lifecycle in the user domain after the successful Background probe.

## Reporting observer failure and correction

`tests/independent/engineering/v06_build_activity_observer.py:81` expected `publicationEvents == 0`; the count was 2. Every preceding assertion passed. Counts retained from the observation follow.

| Group | Counts |
| --- | --- |
| Parent | terminal 1, attributed Build registration 1, admitted in UTC period 1, candidate settlement 1, settlement time in UTC period 1, parent coordinator completions 0 |
| Events | job 13, clarification 5, dispatch input 7, settlement 3, successful verification 1, approval 2, draft-publication kind 2 |
| Reporting | distinct requested 1, produced 1, completed 1 |

The portal calls `GET .../candidate/publication` to present the exact manifest, approves that digest, and logs out. The inherited `IntegratedClients` body then calls the same GET to compare its digest with the browser's. Both GETs journal `DraftGovernanceStage.ReviewPresented` (state 8), with kind `draft-publication` and no publish outcome. The approval adds an intent projection and a separately attributed scheduling decision with kind `draft-approval`. The journey makes no /publish or /reconcile request. State 0 is a persisted publish claim and state 1 a confirmed receipt. Other governance states record refusal, request, replay and reconciliation separately. Claim and receipt scheduling decisions also use the publication kind with a null state, so testing the kind alone cannot classify them. The native receipt counted only the kind. The classification of its two rows follows the source route and event definitions and awaits the corrected bounded observation for direct native corroboration.

Member activity selects authorized jobs admitted in the half-open UTC window `[fromUtc,toUtc)` using `enqueued_at`. For that cohort, terminal candidate evidence visible in the ledger snapshot can establish completion. Settlement time contributes to elapsed time and the observer retains the in-window settlement count as diagnostics. Completion in the interval is not an additional selection condition. The correction preserves the parent attribution, terminal settlement and reported count predicates and requires only review-presentation rows in the publication family, with zero claims and zero confirmed receipts. The original fixture and projector are unchanged by this continuation.

## Protected proposals

Starting revision `c58747a6b210ce318645276cb5190b037cd71740`. The exact full patches ship in the bundle delivery directory under `protected-proposals/`. They remain unapplied and each passes `git apply --check` against its starting file. No existing fixture, test assertion, migration or mandatory registration changed in the delivered commits.

| Apply after independent review and exact owner approval | Patch SHA-256 | Expected post-image SHA-256 |
| --- | --- | --- |
| 1. `01-reporting-observer.patch` | `fa1b114ede82c2d7978a0d924126ddebacbe7626b04649c335acdb39c079a5b2` | `9e1d93feb742b8ec6d407b7d841710452bbe527b97879fa1b80d31b6b97fa53b` |
| 2. `02-launchd-background.patch` | `3280788a5af769989d3672fac9984838c9581e0814cdaa9198b63c68bb3ea114` | `348ef99877be856144123e63383231fc4a3f033cd55f900eaeaf771bb422b0bf` |

Review the observer against `DraftPublisher.cs`, `PostgreSqlDraftGovernance.cs`, `PostgreSqlSecurityDecisions.cs`, `SchedulingEventProjection.cs` and `MemberActivityReport.cs`. The launchd correction selects Background for both disposable service phases and checks that each exact label is gone after cleanup. It retains verified TLS readiness, durable admission, dispatch suspension, abrupt interruption, changed grants, denial of the revoked grant, admission suspension and queued continuation. After each approval, verify the patch SHA-256, run `git apply --check PATH`, apply the exact approved patch and verify `shasum -a 256 FILE` against its post-image. Commit the authorized correction separately. The preflight validates both the exact selected hashes and protected path scope. The candidate-wide registration inventory remains 112, including 106 on the reference Mac.

## Owner-native procedure

### Reference Mac

Adopt the bundle. If authorized, apply the two protected proposals in order and commit the exact post-images. Select the resulting clean HEAD. Use the existing approved PostgreSQL 17.12, OpenSSL, .NET 10.0.404, Python 3.12+ and pinned browser prerequisites in an ordinary unprivileged terminal. Use an owner-only evidence directory outside the checkout. This scoped wrapper runs GUI and explicit user Background separately, the original shared-client fixture and the observer separately, reporting browser/server, installed joined restore and the final integrity checks.

```sh
export ORCHESTRIX_NATIVE_STATE=/absolute/private/external/evidence
bash scripts/platform/v06-product-batch2-native.sh "$(git rev-parse HEAD)"
```

Require the minimal probe to report GUI/default and user/Background success and record the user/default result separately. Require the GUI lifecycle receipt and the full explicit `launchd-user-background` receipt independently. Running only the Background lifecycle after approval uses `python3 -I -B scripts/platform/v06-launchd-domain-probe.py --lifecycle user Background`. The protected body must report its Background marker and one passing body. Require the original shared-client and installed joined bodies, observer runtime counts, reporting server body and 14 browser checks. If either patch is pending, the wrapper records that test as blocked. Capture the resulting revision and final integrity receipts. A user LaunchAgent runs in the account session. The separately authorized restricted `system` LaunchDaemon and actual pre-login boot sequence retain separate native obligations. [Deployment profiles](../../deploy/pilot/README.md)

### Windows x64 and ARM64

Run independently on each native target and the exact clean product revision under the restricted verifier, with a separately authorized SCM supervisor. Use the same pinned native SDK, toolchain, private state and fixed-volume requirements from the [Windows runbook](../deployment/windows-native-qualification.md).

```powershell
$Revision = git rev-parse HEAD
# Set $Architecture to x64 or arm64 on its matching host.
& scripts/platform/verify-v06-windows-engineering.ps1 -Revision $Revision -Architecture $Architecture `
  -StateParent $StateParent -GitExecutable $GitExecutable -OpenSsl $OpenSsl -OpenSslSha256 $OpenSslSha256
$Worker = Join-Path (Get-Location) 'src/Orchestrix.Worker/bin/Release/net10.0/Orchestrix.Worker.dll'
& tests/independent/platform/windows-isolated-build/windows-cutoff.ps1 -Revision $Revision `
  -Worker $Worker -StateParent $StateParent -Architecture $Architecture
```

Run the existing installed SCM harness, followed by the authenticated Hyper-V isolated Build positives and negatives and both interrupted-supervisor cases. Provision only on the approved private target under its separate authority. Compare native output with the isolated fixture's known image and policy digest. Exercise an unrelated harmless sentinel container and record exact cleanup. Rehearse the [isolated cutoff](../deployment/recovery.md#windows-cutoff-upgrade-and-rollback) across successful migration, failed migration, restore with replacement credentials, same-cutoff rollback and reconciliation of original durable effects. Cross-adapter CMS interoperability, historical keys, independently held digests/custody and representative RTO/RPO are separate acceptance items. Keep receipts for the two architectures separate.

## Managed checks and remaining gates

The native boundary, full Background Worker lifecycle, pre-login LaunchDaemon, full database restore on Windows, current membership authority and key custody require separate evidence. No PostgreSQL IPC, Chromium or launchd execution was attempted again in the managed continuation. The broad V06 journal/commit-acknowledgement, production exception, independent mediation and connection-bound hybrid transport work remains open. Joined monetary reservation and settlement on the imported draft trajectory remains open. The existing two narrow custody exceptions retain their exact scope. No new exception, live inference, provisioning, paid use, cumulative performance or release gate was executed.

| Managed check | Actual result |
| --- | --- |
| `bash scripts/verify-milestone-offline.sh` | Exit 0. Build 15 projects, two existing NU1510 warnings and zero errors. 231 application, 94 persistence, 74 PostgreSQL script, six context, eight managed-tool and ten routing checks passed, zero failures/skips in those runs. |
| `python3 -I -B tests/independent/platform/windows-isolated-build/guest_lifecycle.py` | Exit 0, 12 passed, zero failures or skips. Engine responses were synthetic and the interrupted input frames were real byte streams. The tests exercised active locking, lost-acknowledgement recovery, trust mismatch refusal, exact identity cleanup and repeatability. |
| Worker framework-dependent `dotnet publish -r win-x64` and `-r win-arm64` | Exit 0 for both, with the existing NU1510 advisories and zero errors. Native RID compilation only. |
| Shell syntax, plist lint and exact protected apply preflight | Exit 0. Both plists passed validation, and both proposals remain unapplied. |
| `cutoff-windows` direct native macOS refusal | Expected exit 2 from the macOS build. The first check invoked the Windows x64 binary on the ARM64 Mac and exited 134 before command dispatch. |
| Baseline attempts | The first solution build with `--no-restore` in the isolated checkout exited 1 because nine projects had no restored assets. A restore-enabled build and the final offline build both succeeded. Early audit attempts generated NU1900 for an unwritable default NuGet HTTP cache. The final run used a task-local absolute HTTP cache with auditing enabled. The first run of the additive guest fake produced four failures and one error because the fake read the filter flag in place of the filter value. The corrected fixture passed nine cases with unchanged production predicates. |
