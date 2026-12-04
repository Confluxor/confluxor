# T06 scoped local client acceptance

Baseline: T05 merge `70c5eff3cc8305b417b6aff78d6224d2276b5ffa`, macOS ARM64,
.NET 10.0.404. Required local T06 gates passed. Private integration completed at
`584354adc2721bfb7fcb4aeab22e1b1389be3cda`: feature/main push, fast-forward merge
and local/remote equality verification exited0, with a clean working tree. No live identity issuer,
inference, hosted draft publication, production database or paid service was used.

## Executed evidence

| Check | Outcome |
| --- | --- |
| Cumulative `bash scripts/verify-milestone-offline.sh` | Exit 0, 15 projects, 2 NU1510 emissions, 0 errors; 416 tests passed, 0 failed/skipped (231 application,87 persistence,6 context,8 managed tools,10 routing,74 scripts). Final integrated log `diagnostics/t06/regression-final.log`, after all production review fixes. |
| CLI contracts and package | Final suite exit0,2 Python tests /35 checks plus clean tool installation using only local package source; no server/Core/web assets. Includes terminal keys, review binding, generation fences, all engineer commands and machine JSON errors. |
| Shared API + CLI | Real Kestrel suite exit0,1 Python test /44 checks, including role denial despite token scope, current ownership, question answer parity, revoked session clearing, credit replay/version and legacy body-limit fix. Also verifies portal omission, invalid ownership/history denial and highest membership revision despite reordered timestamps. |
| Portal source/registration | Exit0,2 Python tests /32 checks (11 strict generated registration,21 JavaScript). No compiler errors or warnings in isolated registration compilation. |
| Rendered portal | Exit0,20 checks. Actual production assets with production CSP, Chromium159, 1280×900 and390×844. Synthetic HTTPS PKCE issuer/API interception; no live sign-in. Keyboard question answer and diff review, exact approval vs separate publish, mismatched report rejection, denial/conflict/revocation, late workspace response discard, no persistent storage, readable responsive layout. Only three intentional HTTP401/403/409 console messages; no runtime errors. Screenshots/logs local under `/private/tmp/orchestrix-t06-browser`. |
| Full workflow client journey | Exit0,1 Python test /37 checks: real Kestrel/CLI Build, portal-contract HTTP client answers the same question, exact candidate review and approval, one publication claim/receipt with replay, scope/admin denial and revocation. This is real API state; browser verification remains a separate synthetic-transport layer. |

## Failures and corrections

- New CLI switch variable collision and an unused parameter were corrected before
  acceptance. A generation-fence test exposed `SelectWorkspaceAsync` throwing on
  in-flight logout; it now returns failure and cannot restore the old session.
- Independent review found control characters in API object **keys** could reach
  human-readable CLI output despite value sanitation. The final formatter applies
  the same terminal-safe rendering to paths; exact JSON remains machine data.
- The original credit route relied on inferred body binding while the host default
  allows zero body bytes. Explicit bounded source-generated deserialization now
  enables that existing contract without lifting the global body restriction.
  Rejected unread HTTP/1 bodies close the connection to avoid keep-alive reuse races.
- A syntactically valid portal callback for another origin could start but never
  serve a working portal. Startup now checks the exact configured loopback listener.
- Source ownership states other than valid verified/assigned work now visibly
  mark a run stale and deny historical detail; focused regression passes. Membership
  projections select the highest revision, preserving correct status with reordered timestamps.
- Chromium startup under the execution sandbox failed with Mach-port permission
  denial; authorized execution was used. Initial synthetic issuer302 escaped test
  interception; a separate intercepted navigation corrected the fixture. This was
  not a production authentication failure or live issuer evidence.
- New server fixture setup errors and restore/network failures are retained in
  local logs; no previously failing gate is concealed or skipped.

- Separate review and manifest responses could disagree before human approval. Both
  clients must compare workspace/task/run, revision, base, diff and report digests.
  The server adds only `reportDigest` to its review response, computed with the
  unchanged v1 representation. Portal and CLI mismatch checks pass. Golden compatibility rerun: exit0,26 checks, original bytes/digests
  unchanged. Existing T05 exact-approval fixture also passed, exit0.

## Acceptance scope and remaining deployment limits

Independent client transport contracts and browser behavior are separate evidence
layers; synthetic browser requests alone do not establish shared server state.
Final integrated client runner exited0:6 Python tests with148 named internal checks
(35 CLI,37 journey,44 server,32 portal) plus20 rendered-browser checks. All passed;
none failed or skipped. `bash scripts/verify-clients.sh` requires existing isolated
Playwright tooling and never installs it automatically. Development integrity against
T05 merge and Core dependency verification exited0. Independent review findings were
corrected and their focused checks retained. All three remote verification workflows remained disabled, and repository visibility
remained private. Integration preserved history and historical branches/worktrees.
Live IdP registration/CORS, other browsers/operating systems, hosted ingress and
production workflow catalog composition remain unverified. The server's existing
loopback HTTPS deployment boundary is preserved. No new provider SDK, runtime
package, migration or persisted data format was introduced. The optional CLI uses
.NET10; temporary Playwright/Chromium verification tools are isolated outside the repo.

## Documentation and independence

Updated README, roadmap, changelog, canonical context, configuration, deployment,
troubleshooting, implementation record, architecture overview/diagram and ADR0032.
Reviewed ADR0016 defaults, ADR0026 membership and ADR0029 workflow execution.
Original operations UI and subscription-first native macOS defaults remain preserved;
team/disabled portal options are explicit and configurable. No provider coupling was
introduced; concrete Git/filesystem and PostgreSQL acceptance remains within T05
evidence. Local logs retain development failures; no warning was suppressed.

Final focused journey compilation reported2NU1510 and1existingCS9124 warning
emissions; other focused Worker rebuilds reported existingCA1416 Unix-file-mode
warnings. The isolated historical serialization oracle retains4IL2026/IL3050
warnings. Final cumulative build:2NU1510,0errors; CLI-only build:0warnings/errors.
