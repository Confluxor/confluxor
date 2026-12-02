# Milestone A verification

The offline acceptance run exercised the .NET 10.0.404 solution, Npgsql 10.0.4 configuration and repository code, and PostgreSQL operator script fixtures. PostgreSQL 17.12 and the applied test migration are the operator-reported baseline. Live acceptance of this milestone remains pending.

| Command | Exit code | Outcome |
| --- | ---: | --- |
| `bash scripts/verify-milestone-offline.sh` | 0 | Ran the commands below, generated a sanitised summary, verified the pinned migration checksum and checked Git whitespace. |
| `bash scripts/verify.sh` | 0 | Build exit 0. Nine projects built with zero compiler warnings and zero compiler errors. Offline test command exit 0. Application 231 passed, persistence and migration 82 passed, both with zero failures or skips. |
| `python3 -I -B scripts/postgresql/test_offline.py` | 0 | 69 passed, zero failed, zero skipped. |
| `git diff --check` and `git diff --cached --check` | 0 | Tracked changes passed whitespace validation. A separate Git whitespace scan covered changed untracked paths. |
| `git diff --cached --exit-code` | 0 | No staged changes. |
| `shasum -a 256 src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/*.sql` | 0 | Both source migration checksums recorded below. |

Total offline results were **382 passed, zero failed and zero skipped**. These include 32 new focused tests. The full run followed internal review of row locking, exact replay, atomic settlement, runtime ACLs, production observation and scoped cleanup. NuGet auditing was enabled for direct and transitive dependencies. Restore used up-to-date artifacts and reported no audit warnings. A fresh advisory feed retrieval was not established. The host emitted a macOS CSSM loader notice outside the compiler counts.

| Embedded SQL | SHA-256 |
| --- | --- |
| `1__initial_schemas.sql` | `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8` |
| `2__execution_persistence.sql` | `6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021` |

## Evidence and acceptance limits

- Application tests use fake providers and an injected synthetic store. They check dispatch gating, duplicate requests, local policy denial, acknowledgements, interruption, accounting and quarantine of private provider output.
- Persistence tests use synthetic connections and model evidence. They check bound parameters, mapping, source purpose, pre-cancellation, redacted diagnostics, the migration catalog and live entry point validation. PostgreSQL execution of migration 2, effective privileges, repository concurrency and transaction rollback require the operator run.
- The script suite uses fake executables, synthetic credentials and administrative fixtures. Native Keychain lookup and operational verification are unverified on the actual host in this milestone.
- The operator previously reported 46 manual security assertions and 175 successful Phase 8.3 live migration assertions. After the corrected password-file handling, the Swift-backed operational verifier passed 15 of 48 checks, with 33 failures and zero skips. The credential retrieval cause is unconfirmed. [Historical evidence](phase-08.3-live.md)
- This session performed zero actual PostgreSQL connections, Keychain retrievals, migrations or inference requests. It made no production configuration or host changes and incurred no external spending.

The live command expects 48 operational security assertions and 11 persistence check groups, plus verified production metadata comparison. Run it only under the documented test authorisation. [Operator acceptance command](../../scripts/postgresql/README.md#milestone-a-live-acceptance)
