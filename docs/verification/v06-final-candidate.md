# V06 implementation candidate and qualification limits

The owner approved the optional HTTPS and ingress transports, retained Npgsql
investigation, supervised hybrid SSH, independent Git assessment, archive and
credential epochs, and the empty stock exception registry. The exact architecture
approval is retained alongside the exact protected approval and their original
candidate applicability. [Architecture approval](v06-owner-approvals/owner-architecture-approval.txt)
· [Protected approval](v06-owner-approvals/owner-protected-approval.txt)

## Exact earlier checkpoints

| Input | Git revision |
| --- | --- |
| Adopted product | `dcf70bbb828b9ea9cdd0004fffb6576071ab81de` |
| Qualification with protected proposals 01–04 | `d256661154c1ef012ac050afb3b926667e336571` |
| Protected base | `b79d4046db50e2ce61804785419dad644e800083` |
| Primary main at start | `c4088d84b8ce9f28846b138abba3ae5d2a51d727` |

The approved 23 post-images and 13 unaffected historical images remain evidence
for the qualification revision. Its 126-suite registration has 120 mandatory
reference Mac workloads. The product uses its existing registration. Nine
affected registered suites, including Workflows and exact approval, passed at
`d2566611` in `diagnostics/v02/verification-wvrfz97m/summary.json`. The
successful wrapper workloads are retained separately from its exit 1.

## Nine native failures

| Workload | Selected and entered | Finding |
| --- | --- | --- |
| T05 migrations | 5 selected, 0 entered, 1 setup error | The temporary T05 migration driver aborted when invoked through `dotnet <driver> legacy apply <port>`. The matching PostgreSQL log records an unrecognized configuration parameter. Legacy migration 19 reads `orchestrix.runtime_role` and the old runner sets it for the portable lineage only. The candidate supplies the previously verified role in the same transaction for both lineages. |
| V05 pooled checkout | 1 selected and entered, 1 failure | The `--disposable-test-cluster` .NET driver exited -6. Its private PostgreSQL log records the configuration error also seen in the standalone legacy migration. |
| V04.1 relation checkout | 1 selected and entered, 1 failure | The `--disposable-test-cluster` .NET driver exited -6. Its private PostgreSQL log also records the configuration error. |
| T07 restart and restore | 1 selected and entered, 1 failure | The pilot .NET driver exited -6. Two disposable database lifecycles are recorded without the configuration error. The retained output omits the action and exception. The shared cause is unconfirmed. |
| Encrypted archive | 1 selected and entered, 1 failure | A .NET child exited -6. Three disposable database lifecycles and three sanitized authentication failures are present. These counts do not distinguish a credential refusal assertion from the failing child. |
| Native migration driver | 4 selected and entered, 2 pass, 2 fail | Legacy fresh stopped at 19 after committing through 18. Legacy upgrade passed the interrupted DDL, rollback, unchanged history and planned replay checks, then stopped again at 19 during retry. Portable fresh and portable upgrade both passed. Legacy privileges, runtime checkout and replay require a rerun after migration 19 commits. |
| Publication acknowledgement | 2 selected and entered, 2 errors | Both timed out while waiting for HTTP response headers at `test_installed_runtime.py:265`. Four launches reported ready, the retained Worker output is empty and the proxy has no retained attribution or drop receipt. The successful 14 synthetic selector cases establish parser behavior. The exact native timeout stage is still unknown. |
| Installed engineering seed | 1 selected and entered, 1 failure | The final job failed the `Completed` equality predicate at `qualified_runtime.py:234`. The retained Worker log is empty and omits the state/reason. Git supervision, provider, scheduling and accounting are hypotheses pending the bounded diagnostic. |
| T06 client journey | 1 selected and entered, 1 failure | Reproduced at the exact qualification revision. The generated `Journey.dll` throws `TargetParameterCountException` on the reflection call to `EngineeringWorkflowApi.Map`. Supplying the fifth argument in the generated project passed the original body and all 37 checks. Proposal 05 leaves the protected fixture unchanged. |

The runner fix changes neither lineage's SQL bytes nor migration identity.
The independent SQL probe reproduces SQLSTATE 42704 without the binding, checks
rollback, and applies the same SQL with the transaction-local role before
checking SELECT/INSERT-only privileges. This is managed-disposable WASM data,
separate from native physical checkout and restore verification.

## Requirement dispositions

| Requirement | Executable changes | Remaining implementation and qualification |
| --- | --- | --- |
| R-GOV-001 | Queue v2 records durable admission and outcome. Reporting, telemetry export and incident delivery emit typed authority evidence in the mandatory journal. The enforcement map names the added source boundaries. | Partial. Exhaustive tracing and authority for every application, delegated or administrative effect remain open. Independent semantic review has its own gate. |
| R-GOV-002 | Report disclosure rechecks current identity and scope after durable evidence. Report delivery checks provisioned recipients. Operational export records exact scope and request digest and preserves uncertain delivery. Incident delivery checks current policy under the incident lock. Work-source reads recheck the credential epoch. | Partial. Complete prevention across all direct and delegated paths, withdrawal serialization across receivers, durable recovery and native adversarial qualification remain open. |
| R-GOV-003 | Versioned, independently digest-pinned eligibility, exact typed operation and resource binding, separate reauthentication, a committed single-use PostgreSQL admission, and serialization with owner restoration. Typed approval evidence and a separate observation path bind potential effects without issuing authority to retry. The stock registry is empty. | Implemented with verification outstanding. The native additive fixture builds and remains pending for both lineages, including journal refusal, concurrent restoration, replay and observation. Independently verify deployed owner and audit authority. |
| R-SEC-036 | Optional HTTP/1.1 libcurl/OpenSSL handler with live negotiated-group check, verified chain, hostname and optional qualification pin. Optional Envoy mTLS ingress with per-request group evidence and restart-persistent nonce refusal. Optional isolated OpenSSH hybrid profile. Existing classical profiles stay selectable. | Partial. HTTPS request transport passed synthetic wire checks. Envoy actual-image and Windows guest/rekey acceptance remain outstanding. Npgsql lacks a maintained pre-authentication named-group control. Git-owned HTTPS and SSH transfers lack separate qualification and production strict owners. |
| R-SEC-040 | POSIX CMS archive-set inventory and exclusive epoch fence, independent old/new custody, multi-archive verification, activation, history recovery and retention-aware retirement. Operator credential transitions pin backend receipts and fence Worker, TLS, pool, gateway and work-source entry points. | Partial. Windows multi-archive coordination, automatic per-backend cutover and actual backend physical-session revocation, trust and identity migration remain open. Independent installed-custody and restart acceptance remain separate. |

The tally is **1 independently verified, 34 implemented with verification
outstanding, 4 partial**. Strict Npgsql still refuses the unsupported guarantee.
No transport dossier advances a requirement on the strength of a demonstration
alone. No live inference or spending was used. Main, protected fixtures, existing
migrations and both custody exceptions retain their exact prior identities.

## Verification entry points

- `dotnet build Orchestrix.slnx -c Release --no-restore -m:1 --disable-build-servers -p:UseSharedCompilation=false`
- `dotnet run --project tests/independent/crypto/StrictTransport/StrictTransportChecks.csproj -c Release`
- `python3 -I -B tests/independent/recovery/archive-set/check.py /absolute/trusted/openssl`
- `node tests/independent/persistence/v06-legacy-continuation.mjs /absolute/pglite/package/dist/index.js`
- `python3 -I -B governance/development.py check --base dcf70bbb828b9ea9cdd0004fffb6576071ab81de --worktree`

The candidate handoff carries individual exit codes, selected and entered body
counts, hashes and the guarded native procedure. Run PostgreSQL failures on the
already assigned native Mac. The managed sandbox's System V limitation remains
a separate prerequisite failure. Review the case-specific diagnostics before
any additional fixture changes.
