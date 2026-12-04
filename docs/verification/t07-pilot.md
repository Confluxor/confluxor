# T07 evidence ledger

Status: integrated offline checks passed; committed and privately integrated at
`a8554611bd68c4ec48938707aa3c3bc109d9e01b`. Local and remote main matched;
all three remote verification workflows remained disabled. Deployment
readiness remains blocked by the named implementation and live gates below.
Baseline: T06 `584354adc2721bfb7fcb4aeab22e1b1389be3cda` on macOS ARM64,
.NET 10.0.404, PostgreSQL 17.12. Detailed logs remain local under diagnostics.

| Gate | Executed evidence |
| --- | --- |
| Public-settings planner | 13 tests; valid API/team/local profiles, bounded strict parsing, separate identities, disabled effects, opaque refs, deterministic hashes and unresolved readiness. |
| Operational controls | 2 Python tests: 9 dispatch scenarios and 27 workflow assertions. Stop-only admission/dispatch/publication/provider fences, awaited and queued acquisition/invocation boundaries, Build checkpoints, drain, uncertain holds and durable claims. |
| Portable PostgreSQL journey | 1 Python test / 35 C# assertions: actual GitHub adapter with three pinned synthetic HTTP reads; map/fund/ask; process and server restart; resume/check/exact review; simulated lost publication response; real custom-format pg_dump and pg_restore into a second disposable cluster; artifact hashes and full scheduler state; no blind POST retry; read-only receipt recovery and revoked membership denial. |
| Source revision compatibility | 1 Python test / 4 assertions (the initial printed count of 3 omitted the later pinned-oracle digest assertion): isolated historical reflection oracle versus production generated metadata, exact bytes and lower-case SHA-256 preserved with reflection default disabled. |
| Integrated pilot runner | `python3 -I -B -m unittest discover -s tests/independent/pilot -p 'test_*.py' -v`: exit 0, 17 tests, 0 failures/skips. Inner C# checks are reported separately, not added to wrapper test counts. |
| Cumulative offline regression | `bash scripts/verify-milestone-offline.sh`: exit 0; 15 projects, 2 warnings, 0 errors; 416 tests (231 application, 87 persistence, 6 context, 8 managed tools, 10 routing, 74 scripts), 0 failed/skipped. |
| Existing optional clients | `bash scripts/verify-clients.sh`: exit 0; 6 Python tests / 148 internal checks plus 20 rendered browser checks, 0 failures/skips. Synthetic API/CLI journeys work independently of portal deployment. |
| Remote EC2/issuer/model/IAM/ingress/encrypted backup | Unverified; no live operation performed. See the eleven named owner-role gates in the [pilot package](../../deploy/pilot/README.md). |

The waiting-for-owner phase preserves a funded allowance, question and owner binding;
no execution reservation is acquired before required evidence is supplied. During
Build the fixture verifies a real USD 5 reservation, then local-only completion
settles zero and releases that reservation. This follows the existing pause-before-
execution contract; it does not invent paid usage to satisfy the scenario wording.
The rehearsal never loads a real source credential or contacts GitHub. Local test
backup is private plaintext synthetic data, not encrypted cloud-backup acceptance.

## Defects and failed development checks

The actual GitHub adapter initially returned inaccessible under reflection-disabled
JSON defaults because `HttpIssueSource.Version` used implicit reflection metadata.
The enhanced rehearsal stopped before later phases (Python exit 1, child SIGABRT).
Typed `IssueSourceJsonContext` preserves the historical `SourceIssue` representation.
The special-character/null/date-offset/collection vector has SHA-256
`8ec5ebd754594c3b66a9418dceca2cd8505f1a4337242b2117a4b5115c00f4dd`.
No source revision contract or persisted scheduling format changed. This establishes
that path under reflection-disabled execution, not whole-host native AOT support.

Development failures retained locally: initial control configuration syntax error;
two new fixture projects sharing obj/apphost output (fixed by separate directories);
two network-restricted source compatibility restores interrupted at exit 130, then macOS `/var` versus
`/private/var` project path error (fixed by canonicalizing the temporary directory).
No assertions were weakened. Independent review identified the queued provider-factory
stop window; the final delegate now rechecks before acquisition as well as invocation.

Existing warning families remain unsuppressed: NU1510 redundant Hosting package,
CA1416 UnixCreateMode portability sites, and CS9124 in linked fixture code. The first full
build counted 4 warnings; final incremental build counted 2 NU1510 warnings. Fixture
builds may re-emit warnings independently.

## Limits and readiness

Stops are cooperative process-lifetime fences, not rollback of effects already in
flight. Environment changes require recomposition/restart. Publication stop also
denies read-only publication reconciliation until a reviewed restart; it never
resets a claim. Historical v1 manifest/report digests and immutable SQL are unchanged.
No new provider dependency enters Core; controls are optional and existing defaults
remain unchanged. EC2 and Bedrock remain optional review profiles. Original native
macOS subscription-first defaults are preserved. Linux/Windows execution of these
new controls and Linux confinement remain unverified.

The stock management entry point still lacks production engineering plan/estimate
composition; remote ingress/callback composition, artifact pins, target confinement,
IdP, IAM, model/price/usage and encrypted recovery need separate implementation or
live evidence. A valid plan is deliberately not deployment-ready. Canonical T07-4
requires an open live acceptance plan, not unauthorized deployment; T08 may follow
scoped offline acceptance. No SLA, production readiness or V1 release claim is made.

No paid inference, external spending, production database mutation, cloud provisioning,
hosted product publication or public release occurred. Detailed logs remain ignored
under `diagnostics/t07/`, `diagnostics/t07-controls/` and `diagnostics/t07-postgresql/`.
